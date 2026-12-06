# Deal or Force — PortAlpha 0.9.4.3

6 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.4.3** (Android `versionCode` 28 → 29): code mods get windows of their own and twelve simulation passes to replace instead of four; the map at the top speeds and the simulation each make about a quarter less garbage; six formable countries fly flags of their own; windows fitted to the screen no longer swing in size.

---

## Code mods show windows of their own

- **A compiled mod can show a window.** The mod declares it in its manifest (`panels`) and fills it from code with sections, text, figures, bars and buttons. The game draws it with its own window head, sections, type and buttons, in the shell's working area. So a mod's window looks like the game's windows, fits a phone at any interface size, and its words go through the game's translation tables.
- **The window opens from the pause menu's "Mod windows" button.** The button is shown only when a running mod has a window; each mod's window is a tab.
- **The game asks the mod for the window's content** when it opens, after each press, and once a day while it stays open; while the mod answers, the world cannot be written. A button sends the mod an action and shows the line the mod answers with. A mod should queue commands from a button, as the player's own screens do, rather than write the world.
- **A mod cannot show a window its manifest did not declare, or crash the game.** If the window's code throws, the mod's error is shown as a line in the window. A window keeps at most 200 lines of at most 2,000 characters.
- Windows are for compiled mods (C#, F#). GDScript, Luau and worker mods do not have them yet.

## Twelve simulation passes for code mods

- **Eight more passes can be replaced or decorated:**
  - military operations: fronts, offensives and the choice of where to strike (each simulation step);
  - the economy, recruitment, opinions between countries, research, the computer governments' statecraft, events, political mood (each day).

  They join diplomatic acts, logistics, warfare and construction. A mod may run the game's own pass and its own code before or after it, or replace the pass entirely. With no mod installed the game runs exactly as before; the tests check that each pass runs once per step or once per day, and that a mod which forwards to the game's own pass leaves the world identical to the last bit.
- Mods compiled against an older game keep working, because the new passes were added after the old ones.
- **The C# template** adds a count to the economic day and shows a window with figures, a bar and a button that queues a real debt repayment. The game checks that repayment as it checks one from the budget screen.
- The modding guide (EN, RU) and `docs/CORECODE_REPLACEMENTS.md` describe the twelve passes and the windows.

## A quarter less garbage in memory

- **Less garbage on the main thread at the top speeds.** Battle badges and army counters keep their numbers as ready strings and their nations' colours parsed once, instead of making them again on every reading of the world. Battle arrows go into the engine's buffers straight from their lists, not through five fresh copies of every vertex. In a 75-second run at speed 8 the main thread allocated a quarter less (from 13.3 to 10.1 MB per five seconds), and the counters' share fell by half. On a phone that means fewer pauses of the garbage collector during a war.
- **The simulation makes a quarter less garbage per day** (from 1,781 to 1,301 kB on three benchmark seeds). The front staff looks allowed countries up in a table instead of a set, so its pocket flood is 30% faster and its route search 11%. Loops no longer build a throwaway iterator on every pass, buffers are reused between days, and the region centres and the countries' map positions are kept while they do not change. The world is computed exactly as before: its fingerprints are identical on three seeds over a year. The time per day did not change measurably.

## Fixes

- **Six formable countries have flags of their own.** Australasia, Maphilindo, Akhand Bharat, the Bay of Bengal Union and the Union of the Isles flew one founder's flag (Australia's, Malaysia's, India's twice, the United Kingdom's), and Panama reunited flew Panama's. Each now has an original flag in its founders' colours.
- **Windows fitted to the screen no longer swing in size.** A window drawn smaller to fit the screen re-wrapped its text, asked for a hair less room, grew, and shrank again; in one run the engine's message queue overflowed. A window now measures itself once a frame, follows a shrink at once and grows back only with room to spare. The forces window keeps the room it is placed in and no longer stands past it for a moment on opening.
- **Russian.** The save format, the smoothing samples, the F12 line in the key list, copper and steel on the market, the save size in KiB and two Israeli districts were shown in English.
- On a computer with a touch screen the game no longer logs an error when a text field loses focus, because such a computer has no on-screen keyboard to hide.
- The title of the settings window opened from the main menu is now written like the other window heads, not in capitals.

## Known

- Mods that replace or decorate passes are still not certified for network games: every player needs the same mods, and only the game's own command types travel over the network.
- On a phone the diplomacy, economy and army workspaces are still laid out for a computer, only tighter.
