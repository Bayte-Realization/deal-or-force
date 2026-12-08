# Deal or Force — PortAlpha 0.10.2.1

9 December 2026 · Windows x64 and Android · Godot 4.8 RC 2 (.NET 10)

**PortAlpha 0.10.2.1** (Android `versionCode` 30 → 31) is a hotfix for 0.10.2.0: the 1986 scenario is drawn right on
the smaller maps, and the settings list scrolls by a finger from the main menu.

---

## Fixes

- **Scenario ownership follows the map format.** The ownership tables of the 1986, 1854 and 1619 worlds are now
  translated through the province crosswalk of the chosen map. On the Tactical and Compact maps the 1986 world is
  drawn right: West Germany with Bonn, the GDR with East Berlin, and West Berlin an enclave. Before, those maps were cut
  by the Standard map's province numbers.
- **Settings on a phone:** the section list on the left now scrolls by a finger from the main menu too; before, the
  buttons took the drag and the list never moved.

## Known

- The 1986 scenario is a test version; 1854 and 1619 cannot be started yet.
- Mods that replace passes are still not certified for network games.
