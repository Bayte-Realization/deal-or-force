# Deal or Force — PortAlpha 0.11.0.0

14 December 2026 · Windows x64 and Android · Godot 4.8-stable (.NET 10)

Before you lay the first stone, you can see how many workers a building will need and when it will pay for itself. The treasury has a detailed weekly statement, and you can target a nuclear strike down to a single province.

## Starting a campaign

- New Campaign and Scenarios open the scenario list over the main menu globe. It includes scenarios from mods and the local workshop. Browse the descriptions without waiting for a world to be generated each time you switch. Separate buttons take you to country selection on the map and to the editor.
- Lebanon is at war from day one. On 2 January 1986, the Lebanese National Salvation Front is already fighting the government on the map. Hezbollah remains a movement.
- We corrected ownership of Ganghwa Island. It belongs to South Korea in 2024.

## Economy and construction

- GDP measures value added. A factory’s contribution is the value of its output after deducting the goods it consumes and the cost of upkeep. Services, infrastructure and knowledge count separately. Universities, hospitals, laboratories, ports and railways employ skilled workers and contribute to GDP.
- Building costs, staffing, output and upkeep depend on the era of the scenario. The figures cover periods from 1619 to 2024. Once a region has many buildings of one kind, each additional building brings a smaller return.
- Check the construction card before placing an order. It shows the price, construction time, jobs, upkeep and how many years the building will take to pay for itself. Weekly value added is split between goods and services. The card warns you when a shortage of workers or goods will limit output.
- The budget card in Economy shows revenue from taxes, tariffs, trade and state companies. It lists spending on the army, administration, police, welfare, education, health care, debt service and foreign aid. The weekly balance appears at the bottom.
- South Korea collects its full tax revenue from day one in the 2024 campaign. A bug had left the treasury with only a fifth of the amount due.

## Nuclear weapons

- The nuclear strike window lets you target an enemy army in the field, an entire foreign region or a single province. You can also target territory held by factions in a civil war.
- Tactical and strategic warheads have separate stockpiles and storage limits. You must wait 10 days between tactical strikes and 25 between strategic strikes.
- A first strike in peacetime requires confirmation. War is declared before the detonation and the world goes to DEFCON 1. Countries remember who struck first. The victim and its nuclear allies respond immediately.
- Air and missile defences covering the target region can intercept part of a strike. The chronicle records each interception.

## Controls and windows

- On phones, the recruitment panel leaves more room for the first order. The heading no longer wraps one letter per line. Changing the quantity updates the price and limit and shows whether you can place the order. The queue and stockpiles are accessible from the same window.
- Select your troops, press Move or attack and tap or hold a target on the map. Press the button again before choosing a target to cancel. Ordinary taps then select objects on the map again. You can still issue a series of orders.
- The credits open in their own window. Diplomacy has a tab for your influence abroad. The budget and construction cards have a new layout.
- We fixed a bug that could leave only labels visible on a white or grey globe. City names keep clear of one another and of map markers. We also fixed several smaller interface issues.

## Map and memory on phones

- The map uses compact tables to look up regions and province owners. This frees about 15 MB of video memory on a phone and 63 MB on a PC.
- Phones skip fine effects at a distance. Resolution drops slightly as you drag the globe and returns to normal when it stops.
- On a phone with 6 GB of memory or less, the game starts with the compact world map and fast graphics settings on first launch. Your own settings are preserved.
- The game saves your campaign when you switch away. When memory runs low, it frees up space to reduce the chance of Android closing the game in the background.
- The game now runs on Godot 4.8-stable and .NET 10. Unused code is stripped from the Android app to keep it smaller. The Android version code rose from 32 to 33.

## Large worlds, saves and multiplayer

- The game can find participants in wars, allies and countries still able to give aid more quickly. We tested a world with over a thousand countries.
- Population data occupies a compact table in memory and is saved by column. Saves from earlier versions still load.
- Native modules can now handle parts of the economy, demography, trade, supply, fronts and AI diplomacy. The modules in use depend on the build and platform.
- We fixed a cause of multiplayer desynchronisation. The host could retain an outdated list of participants after a country joined a war or signed a separate peace.
- The new GDP calculation and separate warhead stockpiles changed the reference results for the 2024 campaign. In our tests, campaigns with the same seed gave matching results on one or several threads, with native calculations on or off.

## Scenario status

- The 1986 scenario is still in testing.
- Campaigns starting in 1854 and 1619 are not yet available in this version.
