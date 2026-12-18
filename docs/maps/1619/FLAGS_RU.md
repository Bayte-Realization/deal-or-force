# Знамёна на старте 1619 и 1854 годов

В начале кампании игра подбирает рисунок по стране, эпохе и форме правления. [Привязка](../../../game/common/flag_designs/58_banner_bindings.json) может заменить рисунок из каталога готовой картинкой. Проверка [алгоритма выбора](../../../Scripts/Simulation/OpeningBanners.cs#L214) и [каталога спрайтов](../../../Scripts/Simulation/SpriteCatalog.cs#L122) относится к исходной поставке, без модов и ручных назначений.

| Старт | Строк в реестре стран | Рисунок в JSON | Отдельная историческая картинка | Картинка из общего каталога |
|---|---:|---:|---:|---:|
| [1619](../../../game/history/countries/1619/00_roster.csv) | 309 | 272 | 31 | 6 |
| [1854](../../../game/history/countries/1854/00_roster.csv) | 230 | 199 | 7 | 24 |

Подсчёт по файлам. Движения учитываются отдельно. Дополнительные связи для шести знамён заданы в файлах [Дунай](../../../game/common/flag_designs/59_danube_1619.json), [Иран и османские владения](../../../game/common/flag_designs/60_safavid_ottoman_1619.json) и [Моголы](../../../game/common/flag_designs/61_mughal_1619.json). Формат файла сам по себе ничего не говорит о достоверности. «Условный» означает, что для этой композиции в материалах проекта не указан исторический образец указанного года.

## Карта 1619 года

| Код | Что выбрано | Основание |
|---|---|---|
| MUG · Империя Великих Моголов | [Треугольный алам](../../../game/common/flag_pictures/flag_mug_court_1619.png) | [Мотив льва и солнца при Джахангире](../../../game/common/flag_pictures/CREDITS_MUGHAL.md). Современная реконструкция. |
| IRN · Сефевиды | [Лев и солнце на зелёном поле](../../../game/common/flag_pictures/flag_irn_court_1619.png) | [Современная реконструкция Orange Tuesday](https://commons.wikimedia.org/wiki/File:Safavid_Flag.png). [Encyclopaedia Iranica](https://www.iranicaonline.org/articles/flags-i/) подтверждает мотив при Сефевидах и отмечает разнообразие знамён. Точный рисунок и оттенок для 1619 года не установлены. |
| OTT · Османы | [Меч Зульфикар и полумесяцы](../../../game/common/flag_pictures/flag_ott_court_1619.png) | [Современная реконструкция Kevyn](https://commons.wikimedia.org/wiki/File:Zulfikar_flag.svg) по османским знамёнам XVI–XVII веков. В карточке источника прямо оговорена приблизительность рисунка. |
| EGY · Османский Египет | [Зелёно-красное раздвоенное знамя с мечом](../../../game/common/flag_pictures/flag_egy_court_1619.png) | [Рисунок османского военного знамени сипахов, Juris Tiltins](https://commons.wikimedia.org/wiki/File:Sipahi-karogs.png). Условный выбор для Египта. Применение конкретно в этом эялете в 1619 году не подтверждено. |
| BTL · Битлис | [Крепость на скале](../../../game/common/flag_designs/59_eyalets_1619.json#L67) | [Авторская композиция](../../../game/common/flag_pictures/CREDITS.md#L307) по местной достопримечательности. |
| KZY · Малая Ногайская Орда | [Орнамент «бараньи рога»](../../../game/common/flag_pictures/flag_kzy_1619.png) | Поздний этнографический материал о [ногайском войлоке](https://www.caucasushistory.ru/2618-6772/ru/article/view/1488). [Адаптация для игры](../../../game/common/flag_pictures/CREDITS_CAUCASUS.md#L19). |
| KAK · Кахетия | [Крест и кольцо на полосатом поле](../../../game/common/flag_designs/56_banners_1619.json#L89) | Условный рисунок. |
| KTL · Картли | [Бордовый крест с золотой фигурой](../../../game/common/flag_designs/56_banners_1619.json#L87) | Условный рисунок. |
| KBT · Кабарда | [Земельный герб](../../../game/common/flag_pictures/flag_kbt_1619.png) | [Московский «Титулярник» 1672 года](https://commons.wikimedia.org/wiki/File:Coat_of_Arms_of_Kabardia,_1672.jpg). Позже старта на 53 года. [Атрибуция](../../../game/common/flag_pictures/CREDITS_CAUCASUS.md#L7). |
| CRK · Крымское ханство | [Золотой знак на синем поле](../../../game/common/flag_designs/56_banners_1619.json#L85) | Условный рисунок из трёх фигур. |
| NLD · Нидерланды | [Оранжевый, белый, синий](../../../game/common/flag_designs/56_banners_1619.json#L60) | [Исторический Принсенвлаг](https://puc.overheid.nl/PUC/Handlers/DownloadDocument.ashx?ValChk=ChQmud3vN0XLvazDG2dZqQVIFGANpoaZkmeb1fKvw5g1&identifier=PUC_739061_10&type=pdf&versienummer=2#page=137). Оттенки и пропорции игровые. |
| REM · Ремонстранты | [Триколор с пером](../../../game/common/flag_designs/55_banners_and_marks.json#L1610) | Авторский знак [нидерландского движения](../../../game/scenarios/_eras/modern_history/content/common/movements/50_movements_1619.json#L33). |
| ESP · Испанская монархия | [Бургундский крест](../../../game/gfx/flags/flag_esp_traditionalism.png) | [Засвидетельствованный военный мотив](https://ejercito.defensa.gob.es/Galerias/Descarga_pdf/Unidades/Madrid/Ihcm/2018/20180227-expo-banderas-ihcm.pdf#page=12). В игре [современная прорисовка](../../../game/gfx/CREDITS.md#L317). |
| HAB · Наследственные земли Габсбургов | [Чёрная и жёлтая полосы](../../../game/common/flag_designs/56_banners_1619.json#L3) | Условное обозначение владений дома. |
| MOL · Молдавия | [Золотая голова тура на красном поле](../../../game/common/flag_pictures/flag_mol_court_1619.png) | [Реконструкция XV–XVI веков](../../../game/common/flag_pictures/CREDITS_DANUBE.md). Более ранний аналог, точное полотнище 1619 года не установлено. |
| WAL · Валахия | [Чёрная птица с двойным красным крестом над можжевельником](../../../game/common/flag_pictures/flag_wal_court_1619.png) | [Реконструкция по описаниям знамён около 1593–1611 годов](../../../game/common/flag_pictures/CREDITS_DANUBE.md). Использована как близкий по времени образец. |

## Совпадающие коды на старте 1854 года

| Код | Что выбрано | Основание |
|---|---|---|
| IRN | [Золотые лев и солнце на белом](../../../game/common/flag_pictures/flag_irn_court_1854.png) | [Реконструкция каджарского знамени](../../../game/common/flag_pictures/CREDITS_CENTRAL.md#L39). |
| OTT | [Звезда и полумесяц](../../../game/gfx/flags/flag_tur_absolute_monarchy.png) | [Современная прорисовка османского флага](../../../game/gfx/CREDITS.md#L539). |
| EGY | [Полумесяц и восьмиконечная звезда](../../../game/common/flag_designs/57_banners_1854.json#L55) | Условная композиция. |
| NLD | [Красно-бело-синий триколор](../../../game/gfx/flags/flag_nld.png) | Общий нидерландский спрайт. |
| ESP | [Красно-жёлто-красное полотнище с гербом](../../../game/gfx/flags/flag_esp_absolute_monarchy.png) | [История цветов](https://armada.defensa.gob.es/ArmadaPortal/page/Portal/ArmadaEspannola/conocenosespeciales/prefLang-es/02dia-de-las-fuerzas-armadas--07dia-de-las-fuerzas-armadas-2012--01conoce-a-la-armada--00historiade-la-armada--05origen-bandera-espanola-es), [источник рисунка](../../../game/gfx/CREDITS.md#L314). |
| MOL, WAL | [Синее и золотое поля с эмблемами](../../../game/common/flag_designs/57_banners_1854.json#L12) | Отдельные условные рисунки для 1854 года. |
