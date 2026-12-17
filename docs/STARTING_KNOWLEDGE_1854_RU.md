# Стартовые знания на 1 января 1854 года

[Таблица 13 стран](../game/scenarios/1854/content/common/starting_technologies/00_countries.json) исправляет случаи, когда одинаковое исходное значение грамотности скрывало разный производственный опыт. Для остальных стран пока действует прежняя оценка. Полноту исторической карты технологий ещё предстоит проверить.

## Железные дороги

Открытый участок с реальным движением до старта даёт стране `railways`. Это игровое допущение об опыте эксплуатации. Самостоятельная постройка локомотивов не обязательна. Здания, километры путей и готовые маршруты таблица не добавляет.

| Тег | Действовавший участок и источник |
|---|---|
| USA | Первые 14 миль Baltimore and Ohio открылись в 1830 году. [Библиотека Конгресса США](https://www.loc.gov/collections/railroad-maps-1828-to-1900/articles-and-essays/history-of-railroads-and-maps/the-beginnings-of-american-railroads-and-mapping/) |
| CAN | Champlain and Saint Lawrence, 1836 год. [Правительство Канады](https://www.canada.ca/en/immigration-refugees-citizenship/services/canadians/celebrate-being-canadian/teachers-corner/history-theatre.html) |
| TSI | Неаполь — Портичи в Королевстве Обеих Сицилий, 1839 год. [Ferrovie dello Stato](https://www.fsitaliane.it/content/dam/fsitaliane/Documents/fsnews/comunicati-stampa/2019/ottobre/2019_10_05_NS_1_Napoli_Portici_Alta_Velocita_viaggio_180_ferrovia_italiana.pdf#page=1) |
| ESP | Барселона — Матаро, 1848 год. [Музей железных дорог Каталонии](https://museudelferrocarril.org/35museu/pdf/documents/3B-184.pdf#page=27) |
| MEX | Веракрус — Эль-Молино, пассажирское движение с 1850 года. [Почтовая служба Мексики](https://www.gob.mx/correosdemexico/acciones-y-programas/29966) |
| RUS | Петербург — Москва, вся магистраль открыта в 1851 году. [Президентская библиотека](https://www.prlib.ru/news/2217709) |
| PER | Лима — Кальяо, 1851 год. [Энциклопедия Кальяо](https://cdn.www.gob.pe/uploads/document/file/2606572/Enciclopedia%20General%20del%20Callao%20-%20Digital.pdf#page=108) |
| CHL | Первый участок линии Кальдера — Копьяпо, 1851 год. [Национальная библиотека Чили](https://www.memoriachilena.gob.cl/602/w3-article-3401.html) |
| EIC | Бомбей — Тхане, 1853 год. В сценарии территория принадлежит Ост-Индской компании. [Indian Railways](https://rb.indianrailways.gov.in/public/ourOrganization/public/pdf/Diary%20of%20important%20signalling%20parameters%20and%20safety%20in%20railways_3adec5a6_1762857804016.pdf#page=5) |

## Промежуточные ступени

* **QIN** получает `state_manufactories` за опыт государственных ткацких мастерских. [История управления в Сучжоу](https://dfzb.suzhou.gov.cn/dfzb/szdq/201811/3c6ba62050a24cd78456760087c0faaa.shtml) описывает императорское поручение 1646 года и комплекс мастерских.
* **BRA** получает `steam_power`. В 1833 году в Баии пар уже применяли [на сахарных предприятиях](https://ojs.unifor.br/rca/article/download/489/pdf/19905#page=3). По [истории Минтранса Бразилии](https://www.gov.br/transportes/pt-br/assuntos/transportes-no-brasil-sintese-historica), первый участок железной дороги открыли 30 апреля 1854 года, после старта.
* **OTT** получает `steam_power` за применение паровых машин в производстве фесок к 1841 году. [Studies in Ottoman Science](https://dergipark.org.tr/en/download/article-file/13380#page=6)
* **EGY** получает `steam_power` за оснащение [текстильных фабрик в 1820-е годы](https://ndl.ethernet.edu.et/bitstream/123456789/53272/1/7.pdf.pdf#page=99). По железной дороге есть разночтение. [Каталог египетских железных дорог](https://bdd.cealex.org/diffusion/etud_anc_alex/LVR_000202_w.pdf#page=68) и [Science Museum Group](https://collection.sciencemuseumgroup.org.uk/people/ap26972/egyptian-state-railways) датируют открытие первого участка 1854 годом, [публикация Американского университета в Каире](https://datacenter.aucegypt.edu/ebhrc/chroniclesjan06.pdf#page=23) указывает апрель 1853 года. Пока принят более поздний вариант.

## Как изменить сценарий

В папке `common/starting_technologies` слоя `content` сценария добавьте, например, `90_local.json` со строкой `{"BRA":["steam_power"],"USA":["railways"]}`. Следующий файл заменяет список только у указанных тегов. Пустой массив оставляет общие базовые знания, `null` возвращает оценку по грамотности. Идентификаторы берутся из каталога технологий. Игра добавляет всю цепочку `requires` по одному разу. Это условности дерева исследований, исторические источники выше подтверждают только конечные позиции.

Правило действует при создании мира. Загрузка сохранения и переход через 1854 год в партии с 1619 года не выдают знания заново. Проверки находятся в `--early-bookmarks-only`.
