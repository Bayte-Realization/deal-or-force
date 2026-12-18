# Заметные очереди · Clear queues

Скопируйте папку из образцов в каталог модов под именем `example_placement_queues`. Включите мод в списке. В кампании откройте строительство или набор и разместите два заказа в одном регионе. Числа вырастут, а после выхода из режима метки исчезнут. Убедитесь, что под плашкой по-прежнему можно выбрать регион.

В `gui/placement_queues.json` заданы четыре цвета и четыре размера. Полный список ключей находится в `game/gui/94_placement_queues.json`. Чтобы вернуть исходное значение, удалите только соответствующий ключ или отключите этот мод. Штрихи отмечают ожидание. У стройки счёт идёт по площадкам, у найма по формированиям. Игровые правила и принятые заказы сохраняются.

## English

Copy this folder out of the examples to your mods directory as `example_placement_queues` and enable it. Enter construction or recruitment placement, order two projects in one region and check the counts. Try picking the same region through a marker. Close placement to clear the layer.

The file `gui/placement_queues.json` overrides four colours and four measurements. See `game/gui/94_placement_queues.json` for the complete list. Remove an individual key to restore the value below it or disable the mod. Hatching marks waiting work. Construction counts sites and recruitment counts formations. The overlay leaves the simulation and existing orders unchanged.
