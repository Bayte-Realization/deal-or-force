# Dover Dockyard · Дуврская верфь

## English

1. Copy only `dockyard_lesson` from `mods/_templates/` into a **new** `mods/dockyard_lesson/` beside the desktop game. The folder should contain `manifest.json`. Enable **Dover Dockyard** in the mod manager, then start a new **Dover Dockyard · 1618** game as England. Keep global situations enabled.
2. On 1 September select **Dover**. The squadron has **12 ships**. The standard shipyard order tooltip quotes **$45k per hull**. No order is needed. The opening strength is **12,000 soldiers**.
3. With the Bohemian war still active, check **Global Crisis Summits** on 8 September for **Convoys in the Channel**. For a control, open a fresh 2024 scenario. Standard hulls still cost $900M. Disable the mod after the lesson. Re-enable it before loading a lesson save.

This exercise uses the 1619 map and roster. It keeps one war and starts without the stock diplomatic and faction lists. The scenario's `defines.HullPrice1619` halves the early multiplier to `0.00005`. The benefit tapers off by 1854. `history/units/dockyard_1618/80_strength.json` supplies the standing headcount. Keep it aligned with `active` in `90_dover.json`, which also declares 6,000 trained reservists and replaces England's entire fleet list. Service rules determine the final reserve.

Open `common/situations/90_dover.json` in the built-in content editor. Set `min_year` and `max_year` to **unquoted integers** in the source or property tree. Both limits are inclusive and govern new starts. Changing the upper bound to 1619 makes the crisis eligible in other campaigns reaching that year while the mod is enabled. Edit a private copy.

## Русский

1. Скопируйте только папку `dockyard_lesson` из `mods/_templates/` в **новую** папку `mods/dockyard_lesson/` рядом с настольной игрой. В ней должен лежать `manifest.json`. Включите **Дуврскую верфь** в менеджере модов. Начните новую игру **Дуврская верфь · 1618** за Англию. Оставьте глобальные ситуации включёнными.
2. 1 сентября выберите эскадру **Dover**. В ней **12 кораблей**. Подсказка обычного заказа на верфи покажет **45 тыс. долларов за корпус**. Размещать заказ не нужно. На старте в армии **12 000 человек**.
3. Если война в Богемии продолжается, 8 сентября в разделе **Глобальные кризисы и саммиты** появится ситуация **Конвои в Ла-Манше**. Для сравнения откройте новую игру 2024 года. Обычный корпус по-прежнему стоит 900 млн долларов. После урока отключите мод. Перед загрузкой учебного сохранения снова включите его.

В упражнении использованы карта и состав стран 1619 года. Оставлена одна война, исходные списки дипломатии и фракций пусты. Поле `defines.HullPrice1619` в сценарии вдвое снижает начальный множитель до `0.00005`. К 1854 году скидка сходит на нет. В `history/units/dockyard_1618/80_strength.json` указана численность регулярных сил. Поддерживайте то же значение `active` в `90_dover.json`. Этот файл также задаёт 6 000 подготовленных резервистов и заменяет весь список флотов Англии. Итоговый резерв зависит от правил службы.

Откройте `common/situations/90_dover.json` во встроенном текстовом редакторе. В исходнике или дереве свойств указывайте `min_year` и `max_year` **целыми числами без кавычек**. Обе границы включительны и относятся к началу ситуации. Если поднять верхнюю границу до 1619 года, ситуация станет доступной и в других кампаниях этого года при включённом моде. Редактируйте свою копию.
