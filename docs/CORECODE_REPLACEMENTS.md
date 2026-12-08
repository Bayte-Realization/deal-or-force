# Core-code replacements / Замена штатной логики

Copying a `.cs` file with the same class name into a mod **does not** replace the
compiled game. Data overlays replace declared data; a DLL implementing
`IGlobalityMod` can also replace or decorate fourteen explicit simulation passes (eight of them since 0.9.4.3,
`Parties` since the popularity of ideologies, `ForeignSway` since step 9 of the influence design):

| `SimulationPass` | Existing call replaced | Timing |
| --- | --- | --- |
| `DiplomaticActs` | `DiplomaticActs.TickStages` | Each step, before logistics |
| `Logistics` | `LogisticsSystem.TickStages` | Each step, before military movement |
| `MilitaryOperations` | `MilitaryOperations.TickStages` | Each step, after logistics: fronts, offensives, who attacks where |
| `Warfare` | `Warfare.TickStages` | Each step, after movement, before attrition |
| `Construction` | `ConstructionSystem.Tick` | Each step, after doctrine advancement |
| `Recruitment` | `RecruitmentSystem.TickStages` | Each day |
| `Opinions` | `OpinionSystem.TickStages` | Each day |
| `Economy` | `EconomySystem.TickStages` | Each day; the weekly clearing inside keeps its own calendar |
| `Research` | `ResearchSystem.TickStages` | Each day |
| `AiStatecraft` | `AiStatecraft.TickStages` | Each day: the computer governments' laws, deals and plans |
| `Events` | `EventSystem.TickStages` | Each day: what fires and what the computer answers |
| `PoliticalMood` | `PoliticalMood.TickStages` | Each day: whether a country still agrees with its government |
| `Parties` | `PartyPolitics.TickStages` | Each day, right after `PoliticalMood`: the popularity of ideologies, each country on its own day of the week |
| `ForeignSway` | `ForeignSway.TickStages` | Each day, right after the covert operations: each country's stakes of foreign powers on its own day of the week, their passive base about once a month |

"Each step" passes run once per **simulation step**, which is not necessarily a whole day; "each day" passes
run once for every whole day a step crossed (a campaign stepping one hour at a time runs them on the step that
opens the day). All run on the simulation thread: with the world in the background (the usual case, mods
included since 2 December) that is the background thread. New members are only ever appended to the enum, so a
mod compiled against an older game keeps its numbers.
Preserve `campaign.TickScale`, `TickHours` and the built-in system's own daily gates
when implementing rates. No callback runs on a paused paint. There is no new clock,
second economy or parallel battle resolver running beside the original.

Register from `OnLoad`: it runs for every world the mod is bound to, a new game, a loaded save or a
joined network game, and a replacement belongs to one world. (`OnCampaignCreated` runs for a new
world only, `OnCampaignLoaded` for a loaded one; registering there is allowed but covers half the cases.)

```csharp
context.ReplaceSimulationPass(SimulationPass.Construction, (campaign, original) =>
{
    // Before: adjust inputs using the existing world's state and units.
    original(); // Keep the built-in pass, once, on this simulation thread.
    // After: inspect or extend its result.
});
```

Omit `original()` to suppress the built-in pass and supply its complete replacement.
That means owning its feature gates, validation, rates, invariants and balance too.
Do not call the built-in `Tick` separately as well as `original()`. The host guards
the continuation, not arbitrary calls made by trusted .NET code.

- One owner per pass. A conflict names both package IDs and refuses the new owner;
  load order is not an undocumented priority system.
- `ModSimulationPasses.Owner(campaign, pass)` is a read-only diagnostic.
- The returned `IDisposable` lease can be released early. The loader also releases
  every lease on failed initialization and `StopCode`, before unloading its DLL.
- Registration closes after initialization. Repeated, delayed, recursive and
  background-thread continuation calls are refused.
- A callback fault propagates into the normal campaign diagnostic path. There is
  **no automatic fallback after partial writes**, because it could execute costs,
  movement or production twice. Load the last good save after a simulation fault.
- Runtime registrations are not campaign state. Loading a save restarts the enabled code
  mods for the loaded world (before 2 December it did not, and the loaded world ran the
  built-in pass without a word); the same packages must be enabled to reinstall them. A mod's own values go in `context.SetState`/`SetNumber`:
  saved with the world and fingerprinted when present. Fields of the mod's class are not saved.
- Code mods are trusted, not sandboxed. Same packages/assemblies and deterministic
  code are required on every network peer. Network compatibility of this new API
  has **not** been certified; start with single-player copies of saves.

## По-русски

Регистрируйте подмену в `OnLoad`: он вызывается для каждого мира — новой игры, загруженного
сохранения, сетевой игры. С 2 декабря моды с кодом не выключают фоновую симуляцию, и проход
выполняется в фоновом треде.

Это реальные точки замены существующих вызовов, а не подмена любого класса C# или
любого GDScript. Поддержаны четырнадцать проходов из таблицы: пять идут каждый шаг
симуляции, девять (экономика, набор войск, мнения, исследования, решения компьютерных
правительств, события, политические настроения, с шага 4 проекта партий популярность идеологий,
`Parties`, и с шага 9 иностранное влияние, `ForeignSway`) — раз за каждый прошедший день. Оверлеи `game/` по-прежнему
предпочтительнее там, где достаточно данных, условий, событий, YAML и модификаторов.

Вызов `original()` сохраняет штатную работу и позволяет дополнить её до/после.
Без него штатный проход не выполняется. Время — **шаг симуляции**, а не кадр и не
обязательно сутки. Не запускайте собственный таймер для той же механики.

Два мода не могут молча подменить один проход. Регистрация разрешена только при
инициализации и снимается при выгрузке, в том числе после ошибки загрузки. Если
обработчик упал после записи в мир, игра не запускает штатную логику повторно:
это скрывало бы ошибку и могло удвоить последствия. Проверяйте мод на копии сейва.

Пример DLL находится в `mods/_templates/csharp_mod`. Для сборки нужен .NET 10 SDK
и сборка именно установленной версии игры. Инструкции — в README шаблона.

## Executable checks

```powershell
dotnet run -c Release --project Tools/FormableTests -- --mod-simulation-passes-only
```

The checks cover actual `Campaign.Tick` ordering/count, unchanged full campaign
fingerprint when forwarding originals, unload, conflicting owners, failure without
double execution and escaped continuations. The native `--verify-release-0530-only`
probe additionally accepts `--verify-corecode-package <built-template-folder>` to
exercise the production managed loader, real DLL callback and unload.
