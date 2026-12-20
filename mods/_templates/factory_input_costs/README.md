# Factory input costs / Затраты фабрик

## Русский

Пример выключен. Чтобы испытать его, скопируйте папку из `_templates` в каталог модов под именем `example_factory_input_costs`, установите `"enabled": true` в копии `manifest.json` и начните новую кампанию с этим модом.

Когда кабинет ищет способ устранить нехватку чипов, он проверяет, достаточно ли сырья для полупроводниковой фабрики. При нехватке уже закупаемого ресурса он сравнивает дополнительные недельные затраты на материалы с выручкой от местных продаж по текущим ценам. Внутренний спрос включает замещение импорта. Для выпуска сверх него гарантированный экспорт не предполагается. Кабинет пропускает проект, если выручка не покрывает эти затраты. При достаточном снабжении выбор остаётся обычным.

Это проверка расхода материалов. Стоимость самой стройки, обслуживание, будущие цены, рецепты и возможность строить вручную остаются прежними. Строительство может замедлиться, даже если в других странах есть покупатели. Решения ИИ меняют ход кампании.

Параметр `ai_check_input_costs` можно задать у других зданий в `common/buildings`. У нового здания по умолчанию он выключен. При частичном переопределении пропущенный ключ сохраняет прежнее значение. Явное `false` отменяет включение из более раннего файла.

## English

This example is disabled. Copy the folder out of `_templates` into the mods directory as `example_factory_input_costs`. Set `"enabled": true` in the copied `manifest.json` and start a new campaign with the mod.

When the cabinet considers a semiconductor foundry to address a shortage, it checks supplies first. If an input the country already buys is scarce, the cabinet compares the additional weekly material bill with potential local sales at current prices. Those sales include replacing imports. The estimate assumes no guaranteed foreign buyer for the surplus. The cabinet skips the project if sales do not exceed the bill. When supplies are adequate the usual choice applies.

The check covers materials only. Construction costs, upkeep, future market pricing, production recipes and manual orders are unchanged. This can slow investment even when buyers abroad would be available. Different AI orders change the course of a campaign.

You can set `ai_check_input_costs` for other buildings under `common/buildings`. New buildings default to false. Omitting the key in an overlay preserves the previous value. An explicit `false` turns off the check enabled by an earlier file.
