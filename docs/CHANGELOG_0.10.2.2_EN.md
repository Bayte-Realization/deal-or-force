# Deal or Force — PortAlpha 0.10.2.2

9 December 2026 · Windows x64 and Android · Godot 4.8 RC 2 (.NET 10)

**PortAlpha 0.10.2.2** (Android `versionCode` 31 → 32) is a hotfix for 0.10.2.1: the Standard map loads again, the
1986 world is drawn and picked right, countries fly the right flags and are the right peoples, and the 1986 scenario
has a picture of its own.

---

## Fixes

- **The Standard map loads again.** After a format switch in the country picker, and when the game started on that
  map, loading stopped with "provinces.png was cut from a different region layer". In the 1986 world the map's repairs
  that are keyed to 2024's countries (Russia, Ukraine, Serbia, Czechia) were skipped, so the region layer no longer
  matched the province map. The repairs now always run, and a test loads the three maps one after another, as the
  picker does.
- **1986 on the Tactical and Compact maps.** No 2024 borders or labels inside the Soviet Union, the Soviet Union can be
  clicked, and Iraq and West Germany have their real capitals. The picker used to report it was ready while the new
  map was still loading.
- **The flags of 1986.** The Soviet Union flies the Union's flag, not the Russian SFSR's, on its panels and on its
  armies. China, Laos, Czechoslovakia, Yugoslavia and the rest fly their real flags rather than templates. Hong Kong,
  Ethiopia, North Yemen, Bahrain, Kampuchea, the Netherlands Antilles and the Trust Territory of the Pacific Islands
  fly the flags of the time; Macau flies Portugal's, and Mali its own.
- **The insurgents of 1986 fly their own banners.** UNITA no longer flies the flag of the Angola it is fighting. The
  ANC, the EPLF, the FMLN, RENAMO, the SPLA, the Shining Path, the FARC, FRETILIN and the URNG have their own flags.
- **The flags of 2024.** Lesotho, Mali, Myanmar and the Seychelles no longer fly an old regime's flag because the name
  of an ideology matched.
- **The peoples of countries.** The Soviet Union is a state of Russians, the GDR of Germans, Czechoslovakia of Czechs
  and Yugoslavia of Serbs, not of "Sov", "Ddr", "Csk" and "Yug". Once the mods were loaded, the catalogue of peoples
  forgot everything the scenario itself had declared. Those declarations now come back: for the scenario's countries,
  for factions and movements, and for countries founded during a campaign, after a save is loaded too.
- **Hezbollah in 1986 is a movement,** not a country in northern Lebanon. The Bekaa stays Lebanon's, and Hezbollah
  flies its real flag.
- **Settings on a phone:** the section list also scrolls when the finger lands on a section's button. A plain tap still
  opens the section.

## Look

- **The 1986 scenario has a picture of its own** in the Scenarios & workshop window: the world of the morning of
  1 January 1986, drawn from the game's data - the whole Soviet Union, two Germanies, one Yugoslavia - in the tones of
  an eighties atlas.

## Known

- The 1986 scenario is a test version. The Lebanese Civil War is not yet fought on the map from the first day: its
  sides will come with the era's events.
- The 1854 and 1619 scenarios cannot be started yet.
