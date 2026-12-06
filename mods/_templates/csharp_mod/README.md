# Compiled C# mod / Мод на C#

Requires the .NET 10 SDK. Copy this package out of `_templates`, choose a unique
manifest ID, build the DLL, then explicitly enable the package in the launcher or on the game's Mods page.

From the source project, the template references the game's project automatically:

```powershell
dotnet build mods/my_mod/corecode/ExampleCSharpMod.csproj
```

Outside the source checkout, compile against the matching installed game assembly:

```powershell
dotnet build corecode/ExampleCSharpMod.csproj -p:GameAssembly="D:/Games/Deal or Force/data_DealOrForce_windows_x86_64/DealOrForce.dll"
```

Do not distribute a private copy of `DealOrForce.dll` with your mod. The host owns
the shared `IGlobalityMod`/`ModContext` types. The DLL path in the manifest is
`corecode/bin/Debug/net10.0/ExampleCSharpMod.dll`.

`OnLoad` runs for every world the mod is bound to (a new game, a loaded save, a joined
network game), `OnCampaignCreated` for a new world only, `OnCampaignLoaded` for a loaded one,
`OnDayAdvanced` once per advanced day, on the simulation thread. A paused frame is not a day. `OnFrame` must not change
the simulation. Implement `IDisposable` for subscriptions/native resources you own.
The example's small monthly Korean stability change is demonstrative balance, not
a recommended production rule.

Since 0.9.4.3 the example also decorates the economy pass (`SimulationPass.Economy`, one of twelve
passes a mod may replace) and shows a window: `manifest.json` declares it under `panels`, and
`context.RegisterPanel("overview", ...)` fills it with sections, figures, a bar and a button. The game
draws it in its own style; open it from the pause menu, "Mod windows". The button queues a real debt
repayment through `context.ManageDebt`, which the game checks like the budget screen.

С 0.9.4.3 пример также дополняет проход экономики (`SimulationPass.Economy`, один из двенадцати
проходов, которые можно подменить) и показывает окно: `manifest.json` объявляет его в `panels`, а
`context.RegisterPanel("overview", ...)` заполняет разделами, цифрами, полосой и кнопкой. Игра рисует
окно в своём стиле; оно открывается из меню паузы, «Окна модов». Кнопка ставит в очередь настоящее
погашение долга через `context.ManageDebt`, и игра проверяет его так же, как экран бюджета.

Исходники `.cs` из папки `Scripts` сами по себе не подменяют код игры. Нужна
собранная DLL с реализацией `IGlobalityMod`; совпадение имён классов не является
hot-patch. Для замены данных используйте оверлеи. Для замены штатных проходов
дипломатических действий, логистики, боёв и строительства появился явный API
`context.ReplaceSimulationPass(...)`. Пример оборачивает настоящий проход
строительства и сохраняет его результат; подробности и ограничения в исходном
репозитории — в
[CORECODE_REPLACEMENTS.md](../../../docs/CORECODE_REPLACEMENTS.md).
Этот код доверенный, не изолированная песочница. Проверяйте сохранения и
детерминизм отдельно.
