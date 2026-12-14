# Deal or Force — PortAlpha 0.11.0.0

14 December 2026 · Windows x64 and Android · Godot 4.8-stable (.NET 10)

**PortAlpha 0.11.0.0** (Android `versionCode` 32 → 33) moves the game to Godot 4.8-stable and rebuilds much of what
lies under the map: an economy that counts what a country really adds and earns from services, a budget you can read
line by line, buildings that show what they will pay back before you lay the first stone, nuclear strikes aimed at
any army, region or province, a lighter and faster game on phones, and a simulation ready for worlds of a thousand
countries. The 1986 world opens with Lebanon already at war.

---

## Economy

- **GDP counts value added.** A factory no longer adds its whole output to the country's wealth: what it burns of
  other goods and what its upkeep costs are taken away first. Services, infrastructure and knowledge are counted on
  their own, so universities, hospitals, laboratories, ports and railways employ skilled people and add to GDP.
- **Buildings fit their era and their region.** What a building costs, how many people it needs, what it produces
  and what its upkeep is now follow the era of the scenario, from 1619 to 2024. Past a sensible number of one kind in
  a region, each new one brings less than the one before.
- **What a building pays back.** Before you order one, the construction card shows what it costs, how long it takes,
  how much value it adds each week (goods and services apart), its upkeep, the jobs it opens and in how many years it
  pays for itself, and it warns you when a shortage of workers or goods will hold it back.
- **The budget, line by line.** The budget card in the Economy window shows where the treasury's money comes from
  (taxes, tariffs, trade and state companies) and where it goes (the army, administration, police, welfare,
  education, health, debt service, foreign aid), and what is left at the end of the week.
- **South Korea in 2024** collects all its taxes from the first day, not one of five.

## Nuclear weapons

- **Strike any army, region or province.** The nuclear strike composer lets you pick the target yourself: an enemy
  army in the field, a foreign region to devastate or a single province, factions of a civil war included.
- **Tactical and strategic warheads are separate.** Each has its own stock, its own capacity and its own cooldown:
  10 days between tactical strikes, 25 between strategic ones.
- **A first strike in peacetime.** You can strike a country you are not at war with, if you confirm it: war is
  declared before the detonation, the world goes to DEFCON 1, every country remembers who struck first, and the
  victim and its nuclear allies answer at once.
- **Missile defence.** Air and missile defence covering the target region can intercept part of a strike; the
  chronicle records every interception.

## The world of 1986

- **Lebanon is at war from the first day.** On 2 January 1986 the Lebanese National Salvation Front fights the
  government on the map, and Hezbollah stays a movement.

## Phones

- **The map takes less video memory.** Regions and owners are now read from the province map through small lookup
  tables instead of two full-size images: 15 MB less on a phone, 63 MB less on a PC.
- **A faster map shader on phones,** which skips the fine effects that cannot be seen from afar, and the picture
  drops to a slightly lower resolution while your finger drags the globe and comes back when it stops.
- **A phone with 6 GB of memory or less** starts with the compact world and the fast phone settings on first launch.
  Settings you have chosen yourself are never overwritten.
- **The game saves when you leave it** and gives memory back when the phone runs short, so Android is less likely to
  close it in the background.
- **A smaller and lighter app:** its code is shrunk when the release is built.

## Look

- **A new look for several windows:** the credits open in their own window, the Diplomacy window has a tab for your
  influence abroad, and the budget and construction cards are new.

## Speed and scale

- **Ready for a thousand countries.** Questions such as "is this country at war?", "who are its allies?" and "who
  can still give aid?" are answered at once however many countries there are, and a world of over a thousand
  countries has been tested.
- **People are stored in one compact table** instead of tens of thousands of separate objects, in memory and in
  saves alike. Saves are written in a new column layout; saves from earlier versions still load.
- **More of the simulation runs in native code** (the economy, demography, trade, supply, the front and AI
  diplomacy), giving exactly the same world as before.

## Fixes

- **Ganghwa Island belongs to South Korea** again, not to North Korea.
- **City names on the map** keep their distance from each other and from their markers, so they no longer overlap.
- Many smaller faults found in the interface during this version's bug hunts have been fixed.

## Technical

- The saved 2024 campaign fingerprints have been re-blessed: the economy now counts value added and services, and
  nuclear stocks are split into tactical and strategic, so the reference numbers changed on purpose. The same seed
  still gives the same world with native code on or off, on one thread or many.

## Known

- The 1986 scenario is still a test version.
- The 1854 and 1619 scenarios cannot be started yet.
