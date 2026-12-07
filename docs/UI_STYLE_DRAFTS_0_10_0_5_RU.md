# Черновики визуального стиля UI для 0.10.0.5 (Multi-Script & Mobile-Safe)

> **Решение владельца (`2026-12-07`):** официально выбран **Draft A (`Sovereign Brass & Parchment Slate`)**, целевой релиз повышен с `0.10.0.5` до **`PortAlpha 0.10.1.5`**.
>
> **Статус:** инженерная спецификация 0.10.0.5 / `PortAlpha 0.10.1.5` (ветка `work/gemini`, внедрение в `T7`). Все имена классов, методов, токенов и порогов проверены по текущему дереву `D:\Godot Projects\dof-gemini`.
>
> **Интерактивный стенд для живого сравнения (вне `res://`):** [ui_style_drafts_01005.html](file:///C:/Users/User/.gemini/antigravity/brain/59d837e1-79ff-4a5d-bfe2-399ec6667954/ui_style_drafts_01005.html) — переключение 3 черновиков на лету, Desktop (`1920×1080`, `100%/120%/175%`) против Phone (`1560×720`, `100%/120%`, `phone_text_size`), и стресс-тест переносов/высоты строк на `EN / RU / TR / HI / ZH (简体/繁體/粵語)`.

---

## 1. Аудит текущей базы и жёсткие рамки 0.10.0.5

### 1.1. Что фактически работает сейчас в `Ui.Colour`, `Ui.Text` и `ScreenChromeUI`

В текущей базе сосуществуют три исторических слоя, из-за которых интерфейс остаётся неоднородным:

1. **Активный скин в данных ([00_skin.json](file:///D:/Godot%20Projects/dof-gemini/game/interface/00_skin.json) и [90_shell.json](file:///D:/Godot%20Projects/dof-gemini/game/interface/90_shell.json)):** нейтральный алебастр `#F2F0EC`, лён `#ECEAE4`, матовый титан `#9B958C` и угольный графит `#222120` → `#171615` (`surface.base = #191817`, `surface.panel = #1D1C1B`, `surface.raised = #252422`, `surface.inset = #0F0E0E`). После «де-желтения» исчезли грязные коричневые оттенки, но одновременно погасла иерархия главного действия: `text.accent` (`#F2F0EC`) слился с `text.body` (`#F2F0EC`), а `shell.brass_hi` (`#9B958C`) и `button.primary_border` (`#9B958C`) стали средне-серым титаном.
2. **Скомпилированные значения по умолчанию ([InterfaceSkin.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Simulation/InterfaceSkin.cs#L43-L295) и [10_materials.json](file:///D:/Godot%20Projects/dof-gemini/game/interface/10_materials.json)):** до сих пор несут тёплую латунь (`text.accent = #efe4c8`, `text.accent_dim = #c9c0a8`, `material.plate.top = #2a2520`, `icon.category.economy = #c9a65a`).
3. **Защита от старого жёлтого в [MenuChromeTheme.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/MenuChromeTheme.cs#L22-L61):** множество `LegacyYellowDefaults` (`#efe4c8`, `#c8bc9d`, `#332c25`, `#a48d68`, `#d89a3c` и др.) заставляет `MenuChromeTheme.Token()` отбрасывать ровно эти hex-коды как устаревшие. Любой новый стиль **не должен** повторно использовать строки из `LegacyYellowDefaults`.

По правилам [atlas-interface.md](file:///D:/Godot%20Projects/dof-gemini/.agents/rules/atlas-interface.md), [UI_ART_DIRECTION_2026_10_26_RU.md](file:///D:/Godot%20Projects/dof-gemini/docs/UI_ART_DIRECTION_2026_10_26_RU.md) и [ANDROID_UI_PASS_2026_12_03_RU.md](file:///D:/Godot%20Projects/dof-gemini/docs/ANDROID_UI_PASS_2026_12_03_RU.md):
- Новые стили реализуются **строго через существующие токены** `InterfaceSkin` / `Ui.Colour` / `Ui.Metric` / `InterfaceMaterials` / `FontCatalog` без введения второго скин-движка и без декоративного шума, конкурирующего с картой.
- Общий словарь экранов — [ScreenChromeUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ScreenChromeUI.cs) (`ScreenHeader`, `HeaderFit`, `FoldOnShortCanvas`, `TabStrip`, `TabButton`, `StyleFolderTab`, `SectionRule`, `ActionRow`, `NumberCell`, `FactRow`, `StructuredFactRow`, `StructuredMetricCell`).

### 1.2. Автоматические инварианты (гейты, которые обязаны оставаться зелёными)

Любая настройка токенов и шрифтовой шкалы в `0.10.0.5` проверяется существующими тестами и пробами:

1. **[InterfaceTypeTests.cs](file:///D:/Godot%20Projects/dof-gemini/Tools/FormableTests/InterfaceTypeTests.cs#L141-L196) (`--interface-type-only`):**
   - `ui.font.micro >= 9`, `ui.font.caption >= 10`, `ui.font.body >= 11`.
   - Строгое возрастание: `micro < caption < body < heading < title < display < display_large`.
   - **`heading >= body * 1.25f`** (ключевое ограничение: при `body = 13` шаг `heading` обязан быть **`>= 17`**, а не `16`!).
   - `display` в диапазоне `[26, 36]`; в шкале не более 10 уникальных ступеней; между соседними ступенями разница `>= 1 px`.
   - `ui.font.track_caps` в `[1, 4]`; `ui.font.leading >= 1`.
   - `FontCatalog` обязан объявлять `ui.default`, `ui.display` (содержащий `"Serif"` или `"Georgia"`, отличный от `ui.default`) и `map.countries`.
2. **[ShellCoherenceTests.cs](file:///D:/Godot%20Projects/dof-gemini/Tools/FormableTests/ShellCoherenceTests.cs#L111-L155):**
   - `shell.tab_height` строго в `[28, 44]` (телефонная высота задаётся отдельным `tab.height.touch`, не ломая настольный контракт).
   - `shell.navigation_height` строго в `[40, 60]`.
   - `ShellLayout.ForViewport(..., touchMode: true)` с нулевыми перекрытиями на `1280×720`, `1600×720`, `1920×1080`, `2400×1080`.
3. **[SpaceFitVerification.cs](file:///D:/Godot%20Projects/dof-gemini/Tools/ExportVerification/SpaceFitVerification.cs#L34-L168) и [InterfaceScale.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/InterfaceScale.cs#L30-L88):**
   - `ui.scale.min_canvas_height = 600`, `ui.scale.min_canvas_width = 1080`, `ui.compact.canvas_height = 820` ([66_interface_fit.json](file:///D:/Godot%20Projects/dof-gemini/game/gui/66_interface_fit.json)).
   - Desktop `1920×1080`: при `120%` холст `1600×900`; при `175%` холст `1097×617` (`CompactCanvas = true`).
   - Phone `1560×720` (Galaxy S22 `2340×1080` в растяжении до 720p, `1 px = 0.5 dp`): потолок `InterfaceScale.Ceiling = min(1560/1080, 720/600) = 1.20` (`120%`), минимальный холст **`1300×600`** (`CompactCanvas = true`, `TouchMode = true`).
   - В обоих коротких режимах (`1097×617` и `1300×600`) **ни один** `ScrollContainer` не имеет права сжаться ниже `FitSqueezedBody = 120 px`, а контролы вне скролла не должны уходить за край экрана (`offscreen == 0`).

---

## 2. Три конкретных черновика стиля для 0.10.0.5

| Параметр | Текущая база (`00_skin` / `90_shell`) | Draft A · Sovereign Brass & Parchment Slate | Draft B · Diplomatic Cartographic Ink | Draft C · Tactical Modern Steel |
| --- | --- | --- | --- | --- |
| **Назначение** | Нейтральный уголь и титан | Эволюция командной латуни + читаемый сланец | Текстовая дипломатия, союзы (`T1`), сделки (`T2`) | 8-скоростной бой, дальние силы, mobile thumb-first |
| **Поверхность базы (`surface.panel`)** | `#1D1C1B` | `#202228` (тёплый сланец) | `#1A1F27` (минеральный индиго) | `#19202A` (оружейная сталь) |
| **Основной текст (`text.body` / `shell.paper`)** | `#F2F0EC` | `#F2EFE6` (контраст `13.8:1`) | `#EFECE3` (контраст `14.1:1`) | `#EAF0F6` (контраст `14.4:1`) |
| **Акцент / выбор (`text.accent` / `shell.brass_hi`)** | `#F2F0EC` / `#9B958C` | `#D8B774` (античная латунь) | `#8CC2B6` (картографическая патина) | `#73B3EC` (стальной циан) + `#F2B449` (янтарь CTA) |
| **Шкала `body / heading / title` (`28_ui_font`)** | `12 / 16 / 20` | `12 / 16 / 20` | `13 / 17 / 21` | `13 / 17 / 21` (`micro: 11`) |
| **Интерлиньяж `ui.font.leading` / плотность `hud.density`** | `3` / `1.00` | `4` / `1.00` | `5` / `1.04` | `4` / `0.96` |
| **Орнамент `shell.ornament_alpha` / `atlas.grain`** | `0.62` / `0.018` | `0.48` / `0.016` | `0.16` / `0.012` | `0.00` / `0.008` |
| **Скругление `button.corner_radius` / `tab.height.touch`** | `3` / `56` | `3` / `58` | `2` / `60` | `2` / `64` |

---

### 2.1. Draft A — Sovereign Brass & Parchment Slate (`draft_a_sovereign_brass`)

**Идея:** сохранить спокойную тёмную массу современного сланца (`#18191D` → `#202228`, без старого коричневого оттенка `#221d19`), вернуть тёплую слоновую кость `#F2EFE6` для текста (в пределах нейтрального теста `|R - B| <= 0.05` в `NewShellTests`) и зарезервировать античную латунь `#D8B774` **строго** за: (1) активной кромкой выбранного раздела в `ShellNavRailView` и открытой вкладки в `StyleFolderTab`, (2) рамкой фокуса `AtlasSurfaceSkin.Focus()` и первичной кнопки `button.primary_border`, (3) бейджами/линией активного состояния. Все hex-значения обходят `MenuChromeTheme.LegacyYellowDefaults`.

#### Токены `Ui.Colour` (`00_skin.json` + `90_shell.json` + `10_materials.json`)

| Роль | Токен | Hex | Контраст vs `surface.panel` (`#202228`) | Где используется |
| --- | --- | --- | --- | --- |
| Главный текст | `text.bright`, `shell.highlight` | `#FBF8F1` | `15.1:1` (AAA) | Крупные цифры `NumberCell`, наведение `button.text_hover` |
| Основной текст | `text.body`, `shell.paper`, `button.text` | `#F2EFE6` | `13.8:1` (AAA) | `FactRow`, `ActionRow`, заголовки `ScreenHeader`, ячейки `ShellCornerView` |
| Мягкий текст | `text.body_soft`, `shell.paper_muted` | `#D6CFC2` | `10.3:1` (AAA) | Подзаголовок `ScreenHeader`, подписи графиков |
| Приглушённый | `text.muted` | `#BDB7AA` | `7.96:1` (AAA) | Левая колонка `FactRow`, второстепенные подписи |
| Подписи / трекинг | `text.caption` | `#AFA99C` | `6.80:1` (AA+) | `SectionRule`, `FigureCaption` |
| Подсказки / неактив. вкладка | `text.hint`, `shell.paper_faint` | `#A29C90` | `5.83:1` (AA) | Плейсхолдеры `LineEdit`, неактивные `TabButton` |
| Второстепенная сноска | `text.faint` | `#958F84` | `4.95:1` (`4.69:1` vs `#21272E`, AA) | Сноски в утопленных колодцах `surface.inset` и на панелях |
| Латунь (актив / фокус) | `text.accent`, `shell.brass_hi`, `button.primary_border`, `accent.primary` | `#D8B774` | `8.8:1` (AAA) | Активная вкладка, полоса `ShellNavRailView`, рамка фокуса, первичный CTA |
| Латунь (вторичная) | `text.accent_dim`, `shell.brass`, `shell.brass_cta` | `#A68950` / `#C9A45D` | `5.3:1` / `7.2:1` | Чекбоксы `ControlSkin`, заполненные шевроны скорости, CTA |
| Фон / колодцы | `surface.background`, `surface.inset`, `shell.well_top` | `#0B0C0E` / `#101114` / `#0E0F12` | — | Фон модалей, списки `PolicyColumn`, колодец `ShellCellsBed` |
| Панели / плиты | `surface.base`, `surface.panel`, `surface.raised` | `#18191D` / `#202228` / `#262930` | — | Рабочие окна, карточки `ActionRow`, поднятые вкладки |
| Строки списка | `shell.row`, `shell.row_alternate` | `#1B1D22` / `#22252C` | — | Чередование строк `StructuredFactRow` |
| Разделители / гравировка | `surface.line`, `surface.line_faint`, `shell.engrave`, `shell.rule` | `#40434C` / `#2D3038` / `#3B3E47` / `#33363E` | — | Линейки `SectionRule`, границы колонок, желобки ячеек |
| Кнопка обычная | `button.fill` / `_hover` / `_pressed` / `_disabled` | `#23252C` / `#30333C` / `#121317` / `#17181C` | — | `ActionButton`, `MenuChromeTheme` |
| Кнопка первичная | `button.primary_fill` / `_hover` / `_pressed` | `#2B271F` / `#3A3427` / `#181510` | — | Главный CTA подтверждения сделки/закона |
| Семантика | `state.positive` / `negative` / `warning` / `info` / `critical` | `#52B87A` / `#CE555A` / `#E2AA52` / `#76C7E6` / `#B578DF` | `>= 4.6:1` | Дельты, полоски статуса `FactRow`, тревоги и `DEFCON` |

#### Типографика и метрики (`28_ui_font.json`, `63_spacing_grid.json`, `90_shell.json`)

- **Шкала (`Ui.TypeStep`):** `micro: 10`, `caption: 11`, `body: 12`, `button: 13`, `tab: 13`, `heading: 16` (`16 >= 12 * 1.25 = 15`), `title: 20`, `screen_title: 22`, `display: 28`, `display_large: 34`.
- **Интерлиньяж и трекинг:** `ui.font.leading: 4` (поднято с `3` для диакритики), `ui.font.track_caps: 1` (автоотключение для не-бикамеральных письменностей, см. раздел 3).
- **Хром и касание:** `button.corner_radius: 3`, `shell.corner_radius: 3`, `shell.ornament_alpha: 0.48` (снижен с `0.62`, чтобы уголки не спорили с текстом), `shell.divider_alpha: 0.72`, `atlas.relief: 0.62`, `atlas.grain: 0.016`, `hud.density: 1.00`, `tab.height: 32`, `tab.height.touch: 58`, `ui.font.tab.touch: 15`.

---

### 2.2. Draft B — Diplomatic Cartographic Ink (`draft_b_cartographic_ink`)

**Идея:** высокочитаемый «бумажный атлас» для текстоёмких экранов 0.10.0.5 — мирных союзов (`T1`: `CultureUnion`, `Consolidation`), многоколоночных сделок и ультиматумов (`T2`: `DealComposerUI`, `UltimatumComposerUI`), доктрин и событий. Матовая бумага `#EFECE3` ложится на глубокий чернильный обсидиан-индиго `#13161C` / `#1A1F27`. Украшательства убраны почти до нуля (`shell.ornament_alpha: 0.16`), главный ритм строится на тонких 1px-линейках (`#37414F` / `#262D38`), увеличенном базовом тексте (`13 px`) и самом щедром интерлиньяже (`ui.font.leading: 5`).

#### Токены `Ui.Colour` (`00_skin.json` + `90_shell.json` + `10_materials.json`)

| Роль | Токен | Hex | Контраст vs `surface.panel` (`#1A1F27`) | Где используется |
| --- | --- | --- | --- | --- |
| Главный текст | `text.bright`, `shell.highlight` | `#FAF7F0` | `15.6:1` (AAA) | Титулы `ScreenHeader`, главные цифры `NumberCell` |
| Основной текст | `text.body`, `shell.paper`, `button.text` | `#EFECE3` | `14.1:1` (AAA) | Условия сделок, списки законов и событий |
| Мягкий текст | `text.body_soft`, `shell.paper_muted` | `#D3CFC6` | `10.4:1` (AAA) | Описания вариантов и подсказки `ScreenHeaderSubtitle` |
| Приглушённый / подписи | `text.muted` / `text.caption` | `#AEACA6` / `#9FA2A6` | `7.1:1` / `6.0:1` | `FactRow`, заголовки `SectionRule` |
| Подсказки / неактивные | `text.hint`, `shell.paper_faint` | `#91969E` | `5.1:1` (AA) | Поля поиска, неактивные вкладки |
| Второстепенная сноска | `text.faint` | `#828892` | `4.8:1` vs `#11141A` (AA) | Метаданные в `surface.inset` |
| Картографический акцент | `text.accent`, `shell.brass_hi`, `button.primary_border`, `accent.primary` | `#8CC2B6` | `8.5:1` (AAA) | Патинированная бирюза чернил: активные вкладки, фокус, рамка выбора страны |
| Архивное золото / пауза | `shell.brass_cta`, `shell.pause_amber` | `#D4BD8A` / `#D9B266` | `8.9:1` | Индикатор паузы, корона/печать союза |
| Индиго-обсидиан | `surface.background`, `surface.inset`, `surface.base`, `surface.panel`, `surface.raised` | `#080A0D` / `#0C0F14` / `#13161C` / `#1A1F27` / `#222934` | — | Чёткое разделение 4 уровней глубины без серого «мыла» |
| Волосяные линии | `surface.line`, `surface.line_faint`, `shell.rule`, `shell.ruled_stroke` | `#37414F` / `#262D38` / `#2D3643` / `#728092` | — | Линии `CreateRuledLine`, границы таблиц и сделок |
| Кнопка первичная | `button.primary_fill` / `_hover` / `_pressed` | `#1A2B2A` / `#233A38` / `#101B1B` | — | Кнопки «Предложить сделку», «Принять указ» |
| Семантика | `state.positive` / `negative` / `warning` / `info` / `critical` | `#52B87A` / `#D65A60` / `#DFAD56` / `#76C7E6` / `#B57BE3` | `>= 4.8:1` | Перевес сил, принятие/отказ в `DealComposerUI` |

#### Типографика и метрики (`28_ui_font.json`, `63_spacing_grid.json`, `90_shell.json`)

- **Шкала (`Ui.TypeStep`, с соблюдением `heading >= body * 1.25f`):**
  `micro: 10`, `caption: 11`, `body: 13`, `button: 13`, `tab: 13`, **`heading: 17`** (`17 >= 13 * 1.25 = 16.25`!), **`title: 21`**, **`screen_title: 23`**, `display: 28`, `display_large: 34`.
- **Интерлиньяж и плотность:** `ui.font.leading: 5` (оптимально для деванагари-матр и турецких заглавных диакритик в многострочных описаниях), `ui.font.track_caps: 1`, `hud.density: 1.04`, `button.corner_radius: 2`, `shell.corner_radius: 2`, `shell.ornament_alpha: 0.16`, `shell.divider_alpha: 0.45`, `atlas.relief: 0.42`, `atlas.grain: 0.012`, `tab.height: 34`, `tab.height.touch: 60`, `ui.font.tab.touch: 15`.

---

### 2.3. Draft C — Tactical Modern Steel (`draft_c_tactical_steel`)

**Идея:** предельно контрастная приборная панель для быстрых кампаний (8 скоростей в `ShellDatePlateView`, фронты, дальние силы `SupportScreenUI`) и **mobile thumb-first** на Android (`1560×720`, `ShellTouchModeBarView`, палец >= `48 dp`). Нулевой декоративный орнамент (`shell.ornament_alpha: 0.0`), практически гладкая матовая сталь (`atlas.grain: 0.008`), холодный графит `#12161D` / `#19202A`, чистый белый текст `#EAF0F6` / `#FFFFFF`, стальной циан `#73B3EC` для активного выбора и янтарь `#F2B449` для скорости, паузы и критического CTA. Поднят пол самого мелкого текста (`ui.font.micro: 11`, `caption: 12`), чтобы сложные иероглифы CJK и деванагари читались без «слипания» штрихов даже при `PhoneTextFloor = 0`.

#### Токены `Ui.Colour` (`00_skin.json` + `90_shell.json` + `10_materials.json`)

| Роль | Токен | Hex | Контраст vs `surface.panel` (`#19202A`) | Где используется |
| --- | --- | --- | --- | --- |
| Главный текст | `text.bright`, `shell.highlight` | `#FFFFFF` | `16.4:1` (AAA) | Телеметрия, боевые потери, активный счёт |
| Основной текст | `text.body`, `shell.paper`, `button.text` | `#EAF0F6` | `14.4:1` (AAA) | `ShellCornerView`, таблицы снабжения, приказы |
| Мягкий / приглушённый | `text.body_soft` / `text.muted` | `#CBD6E2` / `#A4B3C4` | `10.6:1` / `7.3:1` | Подписи строк, состав дивизий |
| Подписи / подсказки | `text.caption` / `text.hint` | `#97A7BA` / `#8B9BB0` | `6.3:1` / `5.3:1` | Заголовки секций, подписи ячеек |
| Сноска в колодце | `text.faint` | `#7E8FA4` | `5.0:1` vs `#10141B` (AA) | Вторичные сноски и фильтры |
| Стальной выбор | `text.accent`, `shell.brass_hi`, `button.primary_border`, `accent.primary` | `#73B3EC` | `7.9:1` (AAA) | Активный режим карты/касания (`TouchModeBar`), фокус, активная кнопка |
| Тактический янтарь | `shell.brass_cta`, `shell.pause_amber`, `state.warning` | `#F2B449` | `9.8:1` (AAA) | Пауза, текущий шеврон скорости `1–8`, срочный приказ |
| Оружейная сталь | `surface.background`, `surface.inset`, `surface.base`, `surface.panel`, `surface.raised` | `#07090C` / `#0B0E13` / `#12161D` / `#19202A` / `#212A38` | — | Чёткие контрастные границы без лишнего рельефа |
| Кнопка первичная | `button.primary_fill` / `_hover` / `_pressed` | `#1B2D42` / `#243D59` / `#111E2C` | — | Быстрые приказы, подтверждение боевого действия |
| Семантика | `state.positive` / `negative` / `warning` / `info` / `critical` | `#44C780` / `#E65A60` / `#F2B449` / `#68C7F0` / `#C07DF2` | `>= 5.1:1` | Организация/боеспособность, дефицит, воздушная тревога |

#### Типографика и метрики (`28_ui_font.json`, `63_spacing_grid.json`, `90_shell.json`)

- **Шкала (`Ui.TypeStep`, с повышенным полом для CJK/Devanagari):**
  **`micro: 11`**, **`caption: 12`**, `body: 13`, `button: 13`, `tab: 13`, **`heading: 17`** (`17 >= 13 * 1.25 = 16.25`), **`title: 21`**, `screen_title: 22`, `display: 28`, `display_large: 34`.
  *(10 уникальных ступеней — ровно в пределах `steps.Length <= 10` из `InterfaceTypeTests.Scale()`, без разницы менее `1 px`).*
- **Thumb-first метрики:** `tab.height: 32`, `tab.height.touch: 64` (`32 dp` на S22), `ui.font.tab.touch: 16`, `control.height: 32`, `control.height.touch: 56` (`28 dp`), `hud.density: 0.96`, `button.corner_radius: 2`, `shell.corner_radius: 2`, `shell.ornament_alpha: 0.0`, `shell.divider_alpha: 0.25`, `atlas.relief: 0.48`, `atlas.grain: 0.008`, `ui.font.leading: 4`.

---

## 3. Бюджет 12 языков, метрики шрифтов и совместимость с `120%` / `175%` + `1560×720`

После завершения `T3`/`T4` игра поддерживает **12 языков** (`english`, `russian`, `french`, `spanish`, `german`, `italian`, `portuguese`, `turkish`, `hindi`, `chinese_simplified`, `chinese_traditional`, `cantonese`). Ниже — точный метрический бюджет по каждому семейству письменностей, проверенный относительно `Ui.Text`, `Ui.Tracked`, `ControlSkin` и `SpaceFitVerification`.

### 3.1. Матрица 12 языков: расширение ширины, высота строки и пороги клиппинга

| Языки (`game/localization/<id>`) | Письменность | Ширина vs `english` | Критичные глифы и риски верстки | Мин. `ui.font.micro` (PC / Phone) | Нужный `line-height` (`ui.font.leading`) |
| --- | --- | --- | --- | --- | --- |
| `english` | Latin ASCII | `1.00×` | Эталонная база | `10 / 16` | `1.25×` (`+3 px`) |
| `french`, `spanish`, `italian`, `portuguese` | Latin + диакритика | `1.15× – 1.30×` | `é è ê ç ã õ ñ`, французские пробелы перед `:` и `« »` (возможен перенос перед знаком!) — в локализации использовать NBSP `\u00A0` / `\u202F` | `10 / 16` | `1.28×` (`+4 px`) |
| `german` | Latin + умлауты | `1.25× – 1.40×` | Длинные неразрывные композиты (`Nichtangriffspakt`, `Verteidigungsbündnis`): в узких `TabButton` / `ActionRow` обязательны `ClipText = true` + `TrimEllipsis` + полный текст в `TooltipText` | `10 / 16` | `1.28×` (`+4 px`) |
| `russian` | Кириллица | `1.25× – 1.35×` | Длинные подписи (`Государственные дела`) + сокращения `млрд`/`трлн`/`тыс` в `ShellCornerTelemetry`; без сокращений рвут ячейки `ShellCornerView` при войне (`9` ячеек) | `10 / 16` | `1.28×` (`+4 px`) |
| `turkish` | Latin Extended (`tr-TR`) | `1.10× – 1.25×` | Верхние диакритики `Ğ ğ Ş ş İ ı Ö Ü`: **1)** `İ` с точкой наверху и `ş/ç` снизу режутся при `ClipContents = true` в кнопках без `padY >= 4`; **2)** `ToUpperInvariant()` в C# превращает `i` в `I` вместо `İ`! | `10 / 16` | `1.32×` (`+4 px`) |
| `hindi` | Деванагари | `0.95× – 1.15×` | Верхние матры над *широрекхой* (`ि`, `ी`, `ै`, `ो`, `ं`, `ँ`) + подстрочные (`ु`, `ू`, `ृ`) и лигатуры с вирамой (`्`). Занимают **до `1.42×` высоты строки**; **нельзя** включать `SpacingGlyph > 0` (`Ui.Tracked`) — разрывает верхнюю линию *широрекхи*! | **`11 / 16–18`** | **`1.42×` (`+5 px`)** |
| `chinese_simplified` | Hanzi (`简体`) | `0.55× – 0.75×` | Высокая плотность черт (`基础设施`, `通货膨胀`); при `10 px` (`5 sp` на телефоне!) сложные иероглифы превращаются в пятно. Трекинг `SpacingGlyph = 1` не нужен | **`11–12 / 16–18`** | `1.36×` (`+4 px`) |
| `chinese_traditional`, `cantonese` | Hanzi (`繁體` / HK) | `0.55× – 0.75×` | Ещё более плотные традиционные глифы (`基礎設施`, `通貨膨脹`) + гонконгские символы HKSCS (`喺`, `冇`, `嘅`, `啲`) для `cantonese`. Запретить синтетический жирный (`variation_embolden` подбирать аккуратно), требовать `Noto Sans TC/HK` | **`11–12 / 16–18`** | `1.38×` (`+4–5 px`) |

### 3.2. Конкретные технические хуки (без коллизий с `T3` Claude)

> **Граница `T3`:** файлы [SettingsApply.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/SettingsApply.cs), [PresentationFonts.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/PresentationFonts.cs), [Localization.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Simulation/Localization.cs) и `game/localization/*/_language.json` сейчас принадлежат задаче `T3` (`work/lang-0100`). Ниже фиксируются точные хуки для согласованной интеграции после завершения `T3`, а также правки, которые можно вносить в неконфликтные файлы UI.

1. **Dynamic TTF/OTF + HarfBuzz против MSDF ([PresentationFonts.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/PresentationFonts.cs#L49-L82) — хук для `T3`):**
   - В `PresentationFonts.Load` MSDF сейчас включается только при `IsMapLabelRole(role)` (`map.countries`, `map.cities` с `MapMsdfPixelRange = 40`), а UI-роли (`ui.default`, `ui.display`, `shell.*`) уже используют динамический растеризатор Godot 4 (Advanced TextServer / HarfBuzz).
   - **Критично сохранить Dynamic TTF/OTF для всего UI и пересмотреть MSDF для `map.countries`/`map.cities` на Деванагари/CJK:** запечённый/рантаймовый MSDF ломает лигатуры и *матры* деванагари, раздувает текстурный атлас на тысячи иероглифов CJK/Cantonese и ломает системный fallback.
   - **Цепочка fallback для `FontFile` ([00_fonts.json](file:///D:/Godot%20Projects/dof-gemini/game/fonts/00_fonts.json), [90_shell_fonts.json](file:///D:/Godot%20Projects/dof-gemini/game/fonts/90_shell_fonts.json)):** `SourceSerif4-*.ttf` покрывает только Latin/Cyrillic/Greek. Сейчас `PresentationFonts.Load` возвращает загруженный `FontFile` напрямую, не привязывая `Fallbacks` к шрифту с поддержкой Devanagari и CJK/HK. На этапе пост-`T3` интеграции нужно оборачивать `supplied` в `FontVariation` с `Fallbacks` (с выровненным `BaselineOffset` для деванагари-матр и согласованным `VariationEmbolden`), а в отладочном QA на ПК проверять с `AllowSystemFallback = false`, чтобы ловить отсутствующие глифы до сборки Android APK.
2. **Убрать `SpacingGlyph = 1` для Devanagari и CJK ([UiTheme.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/UiTheme.cs#L206-L217), [MenuChromeTheme.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/MenuChromeTheme.cs#L125-L135)):**
   - `Ui.Tracked()` сейчас принудительно выставляет `SpacingGlyph = Math.Clamp(tracking, 0, 4)`. Для `hindi` это разрывает верхнюю черту *широрекхи*, для `chinese_*` и `cantonese` бессмысленно растягивает квадратные иероглифы.
   - **Хук:** ввести в `28_ui_font.json` / `00_fonts.json` (или в `Ui.Tracked` через чтение `Loc.Language` / `_language.json` после `T3`) флаг отключения трекинга (`track_caps = 0`) для не-бикамеральных скриптов.
3. **Турецкая ловушка `i → İ` и `I → ı` ([DealOrForceGame.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/DealOrForceGame.cs#L2554)):**
   - Метод `Title(string text, int size, Color color, bool upper)` вызывает `upper ? Tr(text).ToUpperInvariant() : Tr(text)`. На турецком языке `ToUpperInvariant()` портит заглавные заголовки разделов (`SectionRule`, заголовки меню): `"birlik"` становится `"BIRLIK"` вместо `"BİRLİK"`.
   - **Хук:** заменить `.ToUpperInvariant()` в `Title()` (и при обновлении локали в `RefreshLocalisedText`) на `.ToUpper(Loc.Culture)`.
4. **Защита от вертикального срезания в [ControlSkin.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ControlSkin.cs#L31-L196) и [ScreenChromeUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ScreenChromeUI.cs#L346-L379):**
   - В `ControlSkin.Build` сейчас задаётся `theme.DefaultFontSize = Ui.Text(16)` (и отступ `LineEdit` `12×4`, `OptionButton` `10×5`, `TabContainer` `12×8`). При `hindi` (`1.42×` высоты строки) и `turkish` (`İ`/`ğ`) вертикальный `padY = 4..5` в `TabButton` / `StyleFolderTab` (`padX: 10, padY: 4`) и `OptionButton` не даёт диакритике и матрам запас сверху.
   - **Хук:** явно прописывать `theme.SetFontSize("font_size", controlType, Ui.Text(...))` для `OptionButton`, `PopupMenu`, `LineEdit`, `CheckBox`, `TabContainer`, и гарантировать `padY >= 5` (или `tab.height >= 34` / `tab.height.touch >= 58..64`).
5. **Бюджет `SpaceFitVerification` (`120%` / `175%`) и телефона `1560×720`:**
   - **Desktop `1920×1080` @ `175%`** → логический холст **`1097×617`** (`CompactCanvas = true`, т.к. `617 < 820`). При ширине `1097` (минус `64..82 px` левой рейки) рабочему окну остаётся `~1000×520 px`. `HeaderFit` ([ScreenChromeUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ScreenChromeUI.cs#L143-L308)) переносит `TabStrip` в строку заголовка и сворачивает подзаголовок через `FoldOnShortCanvas`, экономя ~`64 px` высоты — критично, чтобы каждый `ScrollContainer` держал `>= 120 px` (`FitSqueezedBody`).
   - **Phone `1560×720` @ `120%` (потолок `InterfaceScale.Ceiling`)** → логический холст **`1300×600`** (`CompactCanvas = true`, `ShellLayout.Compact = true`, `TouchMode = true`, `1 px ≈ 0.6 dp` при 120% или `0.5 dp` при 100%).
   - **Стресс при `PhoneTextFloor = 16` / `18` + `hindi`/`german`/`russian`:** при росте `body 12 → 18` и `heading/tab 13 → 19..20` в `1300×600` заголовок `ScreenHeader` + 1 строка вкладок (`tab.height.touch = 56..64`) + панель KPI `NumberCell` занимают до `~220 px` из `510 px` высоты рабочего окна, оставляя телу прокрутки `~270–290 px` (с запасом `> 120 px`, **но только если** `HeaderFit` помещает вкладки в одну горизонтальную строку или скроллируемую ленту, а `SectionRule` и KPI-карточки не оборачиваются в 2–3 строки из-за длинных немецких/русских слов или высокой деванагари). Поэтому для `0.10.0.5` обязательна комбинация: `AutowrapMode.Off + TrimEllipsis + TooltipText` в заголовках KPI-ячеек, `padY >= 5` для деванагари, и отказ от лишних вертикальных отступов внутри `ScreenHeader` на `CompactCanvas`.
   - **Долг `Ui.ChromeText` ([UiTheme.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/UiTheme.cs#L136-L142)):** `ShellCornerView` (`8–19 px` в `StatCell`) и `ShellTouchModeBarView` (`10 px`) сейчас обходят `Ui.Text`, оставляя на телефоне текст `4–9.5 sp`. В рамках черновиков `0.10.0.5` это документируется как следующий этап адаптации HUD (выдвижная левая рейка и сокращённый набор первичных ячеек на `1560×720`, как намечено в `ANDROID_UI_PASS_2026_12_03_RU.md`, п. 2).

---

## 4. Чеклист адаптации существующих файлов (кликабельные ссылки)

Ниже — реальные файлы в `D:\Godot Projects\dof-gemini`, которые затрагиваются при внедрении выбранного черновика (A, B или C) без изобретения параллельных систем.

### 4.1. Слой данных (основное место применения выбранного черновика)
- [00_skin.json](file:///D:/Godot%20Projects/dof-gemini/game/interface/00_skin.json) — перенести `colors` (`text.*`, `surface.*`, `button.*`, `state.*`) и `metrics` (`button.corner_radius`, `shell.ornament_alpha`, `shell.divider_alpha`) выбранного черновика.
- [90_shell.json](file:///D:/Godot%20Projects/dof-gemini/game/interface/90_shell.json) — обновить `shell.*` цвета и метрики (`shell.brass_hi`, `shell.paper`, `shell.body_*`, `shell.plate_*`, `shell.well_*`, `shell.corner_radius`).
- [10_materials.json](file:///D:/Godot%20Projects/dof-gemini/game/interface/10_materials.json) — синхронизировать `material.plate.*`, `material.well.fill`, `accent.primary`, `lighting.grain`.
- [28_ui_font.json](file:///D:/Godot%20Projects/dof-gemini/game/gui/28_ui_font.json) — выставить шаги шкалы выбранного черновика (`micro`, `caption`, `body`, `heading`, `title`, `screen_title`, `leading`, `track_caps`) с проверкой `heading >= body * 1.25`.
- [63_spacing_grid.json](file:///D:/Godot%20Projects/dof-gemini/game/gui/63_spacing_grid.json) — настроить `hud.density`, `tab.height`, `tab.height.touch`, `control.height`, `ui.font.tab.touch`.
- [59_atlas_surfaces.json](file:///D:/Godot%20Projects/dof-gemini/game/gui/59_atlas_surfaces.json) — обновить `atlas.relief` и `atlas.grain`.
- [00_fonts.json](file:///D:/Godot%20Projects/dof-gemini/game/fonts/00_fonts.json) и [90_shell_fonts.json](file:///D:/Godot%20Projects/dof-gemini/game/fonts/90_shell_fonts.json) — описать fallback-семейства для 12 языков (включая `Noto Sans Devanagari`, `Noto Sans SC/TC/HK`) в связке с `T3`.

### 4.2. Общая тема, масштаб, шрифты и аудит (`Scripts/ui/` и симуляционные каталоги)
- [UiTheme.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/UiTheme.cs) — `Ui.Colour`, `Ui.Text`, `Ui.TypeStep`; доработать `Ui.Tracked` для отключения `SpacingGlyph` на не-бикамеральных письменностей (`hi`, `zh_*`, `cantonese`).
- [InterfaceSkin.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Simulation/InterfaceSkin.cs) — синхронизировать `DefaultColours` с финальным черновиком, чтобы тесты и моды без `00_skin.json` не откатывались к старой палитре.
- [MenuChromeTheme.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/MenuChromeTheme.cs) — очистить или актуализировать `LegacyYellowDefaults` и fallback-аргументы `neutralFallbackHex` в `Token(...)` для внешнего меню, настроек и выбора страны.
- [ControlSkin.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ControlSkin.cs) — добавить явные `SetFontSize` по типам контролов (`OptionButton`, `PopupMenu`, `LineEdit`, `CheckBox`, `TabContainer`) и расширенные вертикальные отступы для деванагари-матр / турецкого `İ`.
- [ScreenChromeUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ScreenChromeUI.cs) — `ScreenHeader`, `HeaderFit`, `FoldOnShortCanvas`, `TabButton`, `StyleFolderTab`, `SectionRule`, `ActionRow`, `NumberCell`, `FactRow`: проверить padding вкладок и `ActionRow` при росте `leading` до `4–5 px`.
- [AtlasSurfaceSkin.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/AtlasSurfaceSkin.cs) — `NavTile`, `TabPill`, `OutlinerGroupBar`, `OutlinerCardRow`, `ToggleFace`, `Focus`: убедиться, что `text.accent` и `button.primary_border` чётко разделяют выбранное и hover.
- [ChromePlateArt.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ChromePlateArt.cs), [MaterialStyles.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/MaterialStyles.cs), [InstrumentMaterials.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/InstrumentMaterials.cs) — кэшированные 9-slice, бевел и зерно через `atlas.relief` / `atlas.grain` и `shell.ornament_alpha`.
- [InterfaceScale.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/InterfaceScale.cs), [WindowFit.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/WindowFit.cs), [WrapGuard.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/WrapGuard.cs), [DecisionReadability.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Presentation/DecisionReadability.cs) — потолок масштаба `120%` на телефоне и `175%` на мониторе, пересчёт `CompactCanvas` и предохранители от схлопывания текста.
- [PresentationSkinRepaint.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/PresentationSkinRepaint.cs) и [SkinOverlayUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/SkinOverlayUI.cs) — живая перекраска панелей без пересборки дерева.
- [DealOrForceGame.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/DealOrForceGame.cs) — `Title()` (ловушка `ToUpperInvariant` для `tr-TR`!) и `StyleButton()`.
- [TouchAudit.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/TouchAudit.cs), [LayoutAudit.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/LayoutAudit.cs), [SpaceFitVerification.cs](file:///D:/Godot%20Projects/dof-gemini/Tools/ExportVerification/SpaceFitVerification.cs), [InterfaceTypeTests.cs](file:///D:/Godot%20Projects/dof-gemini/Tools/FormableTests/InterfaceTypeTests.cs), [ShellCoherenceTests.cs](file:///D:/Godot%20Projects/dof-gemini/Tools/FormableTests/ShellCoherenceTests.cs) — приёмочные пробы и регрессии.

### 4.3. Оболочка кампании (`Scripts/ui/Shell/`) и ключевые рабочие кабинеты
- [ShellContext.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellContext.cs) — `PressedWellStyle`, `BorderedBox`, `CreateRuledLine`, `CreateKeycapBadge`, `AttachPlateFrame`.
- [ShellCornerView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellCornerView.cs) и [ShellCornerTelemetry.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellCornerTelemetry.cs) — верхняя полоса L-угла, компактные единицы (`млрд`/`трлн`/CJK) и перевод `Ui.ChromeText` на адаптивную раскладку телефона.
- [ShellDatePlateView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellDatePlateView.cs) — плашка даты, 8 шевронов скорости (и сенсорный слайдер на телефоне), 5 ламп `DEFCON` и полоса напряжённости.
- [ShellTouchModeBarView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellTouchModeBarView.cs) — 2×2 переключатель режимов касания (`Select / Order / Box / Pan`), особенно критичный для Draft C.
- [ShellNavRailView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellNavRailView.cs), [ShellWorkPanelView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellWorkPanelView.cs), [ShellAlertColumnView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellAlertColumnView.cs), [ShellMapBarView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellMapBarView.cs), [ShellStripView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellStripView.cs), [ShellOrchestrator.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellOrchestrator.cs).
- [ShellEconomyWorkspaceView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellEconomyWorkspaceView.cs), [ShellConstructionWorkspaceView.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/Shell/ShellConstructionWorkspaceView.cs), [ShellLayout.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Simulation/Shell/ShellLayout.cs), [PlatformProfile.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Platform/PlatformProfile.cs).
- Приоритетные экраны (особенно для Draft B / C и многоязычия): [DiplomacyScreenUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/DiplomacyScreenUI.cs), [DiplomacyComfortUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/DiplomacyComfortUI.cs), [DealComposerUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/DealComposerUI.cs), [PolicyWorkspaceUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/PolicyWorkspaceUI.cs), [TradeScreenUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/TradeScreenUI.cs), [ConflictsScreenUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ConflictsScreenUI.cs), [LedgerUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/LedgerUI.cs), [BattleDossierComfortUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/BattleDossierComfortUI.cs), [SettingsUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/SettingsUI.cs), [SettingsRows.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/SettingsRows.cs), [MainMenuUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/MainMenuUI.cs), [CountrySelectionUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/CountrySelectionUI.cs), [ResponsiveCampaignNavigationUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/ResponsiveCampaignNavigationUI.cs), [HudReadabilityUI.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/HudReadabilityUI.cs).

### 4.4. Зона ответственности `T3` (Claude, `work/lang-0100` — НЕ менять напрямую из наших UI-веток до слияния)
- [PresentationFonts.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/PresentationFonts.cs) — принадлежит `T3`: загрузка шрифтов и цепочка `FontVariation.Fallbacks` для Devanagari/CJK/HK + контроль MSDF на картах.
- [SettingsApply.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/ui/SettingsApply.cs) — принадлежит `T3`: переключение `language`, вызов `Loc.Culture`, `RefreshLocalisedText()`, `interface_scale` и `ui_shell`.
- [Localization.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Simulation/Localization.cs) и [FontCatalog.cs](file:///D:/Godot%20Projects/dof-gemini/Scripts/Simulation/FontCatalog.cs) — принадлежат `T3` / каталогам языков; наш UI-слой потребляет только публичные свойства `Loc.Language`, `Loc.Culture` и роли `FontCatalog`.
