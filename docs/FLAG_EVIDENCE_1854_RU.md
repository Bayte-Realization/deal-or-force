# Проверка флагов на 1 января 1854 года

Проверены локальные PNG, их размеры, выборка цветов и сопоставления с [реестром художников](../game/gfx/CREDITS.md). Семь приоритетов внесены в [каталог](../game/common/flag_designs/58_banner_bindings.json). Отметка PD передаёт статус конкретного рисунка на странице источника. Местные копии ранее масштабированы командой. Побайтовое совпадение с оригиналами не проверялось.

## Какие образцы выбраны

| Тег | Готовый PNG без расширения, начало SHA-256 | Почему выбран и на каких условиях |
|---|---|---|
| HAW | `flag_culture_hawaiian` · 6e0b050b | Восемь полос в порядке белая, красная, синяя, белая, красная, синяя, белая, красная. Кантон Союза. [Историческая справка легислатуры](https://jia.capitol.hawaii.gov/sessions/session2026/bills/SB2795_HD1_.pdf#page=1) датирует знакомый рисунок 1845 годом. [Dbenbenn, PD](https://commons.wikimedia.org/wiki/File:Flag_of_Hawaii.svg). |
| PRT | `flag_prt_absolute_monarchy` · 9f015f79 | [Наземный флаг Португалии 1830–1910, Tonyjeff, PD](https://commons.wikimedia.org/wiki/File:Flag_of_Portugal_%281830%E2%80%931910%29.svg). Сложный герб сохранён. Локальный вариант `prt_liberalism` идентичен. Суффикс — имя файла, не указание на режим. |
| AUT | `flag_aut_absolute_monarchy` · c4414edc | [Чёрно-жёлтые цвета Австрийской империи 1804–1867, PD](https://commons.wikimedia.org/wiki/File:Flag_of_the_Habsburg_Monarchy.svg). Геометрическая версия также подходит. |
| LIE | `flag_lie_absolute_monarchy` · 5efa6b36 | [Вариант 1852–1921, Arz, PD](https://commons.wikimedia.org/wiki/File:Flag_of_Liechtenstein_%281852%E2%80%931921%29.svg). Красный у древка, синий у свободного края. [Ориентация полос варьировала](https://www.crwflags.com/fotw/flags/li_hist.html). Признанный вариант для страны, жёлто-красное знамя остаётся уместным для княжеского дома. |
| OTT | `flag_tur_absolute_monarchy` · a30f4819 | Заменяет прежний `flag_tur`. [Османская империя с 1844 года, Orwellianist, PD](https://commons.wikimedia.org/wiki/File:Flag_of_the_Ottoman_Empire.svg). |
| ESP | `flag_esp_absolute_monarchy` · 37d18f76 | [Национальный образец 1843–1873, Ignaciogavira, HansenBCN, SanchoPanzaXXI](https://commons.wikimedia.org/wiki/File:Flag_of_Spain_%281785%E2%80%931873%2C_1875%E2%80%931931%29.svg). Выбрана CC BY-SA 3.0. |
| PAP | `flag_ita_theocratic_rule` · 3052b8eb | [Папская область, торговый флаг 1825 года, также применявшийся на суше, Tibetan Pop Rocks](https://commons.wikimedia.org/wiki/File:Flag_of_the_Papal_States_%281825-1870%29.svg). CC BY-SA 3.0. |

Для ESP и PAP при распространении нужны имена авторов, ссылка на оригинал и [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/deed), указание на масштабирование и сохранение лицензии переработанного изображения. В [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md#flags) проект уже требует сохранять эти сведения. Комплектацию конкретного релиза не проверял.

## Отклонённые и спорные варианты

| Тег | Решение |
|---|---|
| BRA | Оба PNG имеют PD, но `bra_traditionalism` подписан [1822–1853, 19 звёзд](https://commons.wikimedia.org/wiki/File:Flag_of_Brazil_%281822%E2%80%931853%29.svg), а `bra_absolute_monarchy` — [1870–1889, 20 звёзд](https://commons.wikimedia.org/wiki/File:Flag_of_Brazil_%281870%E2%80%931889%29.svg). Нужен отдельный образец промежуточного периода. У геометрического рисунка 19 звёзд, это также требует проверки. |
| CAN | [Правительство Канады](https://www.canada.ca/en/canadian-heritage/services/flag-canada-history.html) подтверждает Royal Union Flag в Британской Северной Америке. Рекомендован `flag_gbr` после уточнения персональной записи о правах. `flag_formable_british_isles` содержит зелёные участки вопреки записи о британском флаге. Канадский Red Ensign с гербом позднее. |
| EIC | Нет подходящего отдельного PNG. У [Ост-Индской компании](https://www.flaginstitute.org/wp/wp-content/uploads/2021/02/Badges-of-the-British-Commonwealth.pdf#page=24) полосатое полотнище. [Красный флаг Британской Индии](https://commons.wikimedia.org/wiki/File:British_Raj_Red_Ensign.svg) относится к другой администрации. |
| QIN, PRU | Китайские монархические PNG воспроизводят [образец 1889 года](https://commons.wikimedia.org/wiki/File:Flag_of_China_%281889%E2%80%931912%29.svg). [Германский триколор 1867 года](https://commons.wikimedia.org/wiki/File:Flag_of_the_German_Empire.svg) не заменяет [прусского орла](https://www.crwflags.com/Fotw/FLAGS/de~pr_c.html). |
| BAV, ARG | Ромбический PNG атрибутирован как [вариант с 1971 года](https://commons.wikimedia.org/wiki/File:Flag_of_Bavaria_%28lozengy%29.svg). Для [аргентинского знамени времён Росаса](https://commons.wikimedia.org/wiki/File:Flag_of_the_Argentine_Confederation.svg) нет достаточного основания переносить рисунок на 1854 год. |

## Все 18 прежних привязок

Все 18 PNG найдены. У них нет индивидуальной строки исходника в первой таблице CREDITS. Старая версия THIRD_PARTY_NOTICES относила национальные флаги к PD общей записью. После проверки общий вывод снят. До публикации стоит установить точные версии SVG, особенно у гербовых рисунков.

| Теги | Рекомендация |
|---|---|
| GBR, FRA, BEL, DNK, LBR, CHL | Приемлемые основные рисунки. Источники — [Канада](https://www.canada.ca/en/canadian-heritage/services/flag-canada-history.html), [Франция](https://www.elysee.fr/la-presidence/le-drapeau-francais), [Бельгия](https://poland.diplomatie.belgium.be/sites/default/files/files/symbole_krolestwa_belgii.pdf#page=31), [Дания](https://denmark.dk/people-and-culture/dannebrog-800-years), [Либерия](https://www.weah.emansion.gov.lr/node/7366), [Чили](https://www.minrel.gob.cl/ceremonial-y-protocolo/emblemas-nacionales). |
| NLD, URY, JPN | Оставить предварительно. Точные пропорции, детали солнца и статус японского флага на январь не подтверждены. |
| RUS, TUN, CHE | [Российский триколор](https://www.crwflags.com/Fotw/Flags/ru.html) уместен как торговый. У [Туниса](https://www.crwflags.com/FotW/FLAGS/tn.html) исторически близкая основа. Для [Швейцарии](https://www.eda.admin.ch/dam/countries/countries-content/canada/en/Origin-of-the-Swiss-Flag_EN.pdf#page=1) сверить пропорции креста 1848–1889. |
| OTT, BUE | Замена OTT выше. У [Буэнос-Айреса](https://www.crwflags.com/Fotw/FLAGS/ar~b.html) существовало общее знамя с Аргентиной. Точный оттенок не установлен. |
| CRI, BOL, DOM, PER | Перепроверить современные гербы [Коста-Рики](https://www.crwflags.com/FotW/FLAGS/cr.html), [Боливии](https://www.crwflags.com/Fotw/FLAGS/bo_1851.html) и [Доминиканской Республики](https://www.crwflags.com/FotW/FLAGS/do.html). У [Перу](https://app4.ign.gob.pe/capitulos/uno/estado.php) безгербовое полотнище условно передаёт цвета. |
