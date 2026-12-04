# Deal or Force — PortAlpha 0.9.3.6

3 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.3.6** (Android `versionCode` 24) gathers the work of 2–3 December. It is mostly about modding: a mod manager in the settings, an event editor, the World mechanics window with ready settings, and one scenario on three maps. Long campaigns are also faster, and buttons and type on phones have grown to fit a finger.

---

## World mechanics

- **The World mechanics window.** Country picker → World format → the Mechanics row or "All mechanics…". It lists 78 mechanics in 9 groups. Each one says what it adds, what stays when it is switched off, and what it needs: aviation, drones, artillery and air defence, for example, do nothing without long-range forces. The choice applies to the campaign you start; the scenario itself does not change.
- **Ready settings in one press:** As the scenario has it, A world without the bomb, The bomb is never used, Steady states, A fragile world, The age of sail, The ancient world. A set changes only the mechanics it names, and it changes the rules, not the map.
- **Mechanics that decide how the world is built** (international organizations, de facto factions, historical leases) go in before the world's history: the world is built again with the same seed. Without organizations, the starting blocs become ordinary alliances.
- **A mod's or a scenario's own mechanics, without editing files by hand.** Scenarios & workshop → World mechanics → "Save to my mod" or "Save to the scenario…". The mod's players start with those mechanics, and nobody has to tell them what to switch.
- **Three switches that changed nothing now work:** union cohesion, the demographic cycle and crisis diplomacy. A campaign nobody switched is the same, byte for byte.
- **The screen shows each mechanic as the game sees it.** Elections, parliaments, disasters, world situations and about a dozen more used to read as "off" while they ran.
- For modders: `common/mechanics` (group, order, `requires`, `at_start`, `hidden`) and `common/mechanic_presets`; names in `feature.<id>.name`, descriptions in `.desc` and `.off`.

## Modding and editors

- **A mod manager** in the settings of the menu and the campaign, on a computer and on a phone. You can switch mods on and off, change their order, see versions and file conflicts, install a mod from a file and save your own mod as a file.
- **An event editor** (Scenarios & workshop). Conditions and effects are picked from the whole scripted language, 69 effects and 97 conditions, with search, help and the block read out in words. An answer can lead to the next event after N days (`next`, `next_days`), the file's chains are drawn as a graph, and "Try it in the game" puts the event in front of your country at once.
- **One scenario on three maps.** A world made on the Standard map (34,138 provinces) plays on the Tactical and Compact maps: owners, regions, capitals, armies and fronts are carried over at start. The map editor has a "Map format" switch, and a scenario can keep a world of its own for each map.
- **A new country from a mod.** A tag the world does not have is founded on the first morning on the regions and provinces given to it.
- **A scenario's starting relations** (alliances, truces, wars) are set in the map editor.
- **Province tables belong to a map format:** a mod and the country editor keep one table per map.
- **C# and F# code mods no longer slow the world down.** Code mods run on the background thread, survive a loaded save and keep their own saved state. With a C# mod the world runs at 18.7 days per second on a PC instead of 2.2, and at 7–9.7 on a phone instead of 3.6.

## Speed

- **Long campaigns slow down less.** The front staff of countries at war overseas searched every day for a way over land to places land does not reach. Now the table of passable land is built once per arrangement, and dead ends are remembered. On a save from 2033 a day takes 193 ms instead of 247, 5.2 days per second instead of 4.0, with the same world bit for bit.
- `SimBench --aging` writes every pass and every garbage collection to a CSV.

## Interface

- **Buttons on phones have grown to fit a finger** (measured on an S22, in dp):
  - main menu 17–22 → 30–44;
  - country picker 18 → 30;
  - World mechanics tabs 16 → 28;
  - pause menu 20 → 30, Continue 22 → 40;
  - drop-down items 11 → 28;
  - window crosses 14–16 → 32, in about 70 windows at once;
  - map modes 21 → 28.
  Instead of eight tiny speed chevrons there is one bar: a tap picks a speed, a drag changes it. The PC layout is unchanged.
- **Type on phones.** Every font size passes through one scale, and the smallest text has grown from 5 to 8 sp.
- **The console command `touch`** and the launch argument `--touch-audit` find the targets on screen that a finger cannot hit.
- **Alerts in the Russian interface are in Russian.** The old alert list no longer stays over the new shell in the language of the first frames, and army group names are translated.
- **Country names on the map** follow a change of language in a paused campaign too.

## Tools

- **Dead code, wave one:** 131 members that no code, tool, mod or data uses were removed.
- **The Windows build** carries the native kernels or stops with an error, instead of shipping without them.

## Known and not verified

- The network lobby has no choice of mechanics: the window works in single player, hotseat and observer games.
- The new shell is still crowded on a phone: 45 buttons at rest. The diplomacy, economy and army workspaces are still PC layouts.
- A ready set of mechanics cannot yet be saved from the window into a mod's `common/mechanic_presets`, and a mechanic can be taken out of a mod's file only in the content editor.
- Windows and Android builds of 0.9.3.6 were made on 3 December but are not published yet: they are not on itch.io or in any store.
